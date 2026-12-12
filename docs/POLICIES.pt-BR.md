# Referência das políticas (ADMX/ADML)

> Gerado automaticamente por `tools/New-PolicyReference.py` a partir de `ADMX/WinAutoRepair.admx` e `ADMX/pt-BR/WinAutoRepair.adml`. English version: [POLICIES.md](POLICIES.md).

Todas as políticas ficam em **Configuração do Computador > Modelos Administrativos > WinAutoRepair (SFC, DISM e Limpeza de Disco)** e gravam em `HKLM\Software\Policies\WinAutoRepair`.

No Intune elas aparecem com os textos em inglês (o Intune aceita somente ADML en-US); o nome em inglês de cada política está indicado abaixo.

**Convenção:** *Não configurada* = valor padrão do mecanismo. *Desabilitada* = desligamento explícito (para DISM, SFC, Limpeza de Disco, limpeza de perfis e autoatualização: o recurso é desligado).


## 01 - Agente e Ativação


### Habilitar o agente de manutenção automática WinAutoRepair

*Intune (en-US):* **Enable WinAutoRepair automatic maintenance agent** &nbsp;·&nbsp; *ID:* `WAR_Agent` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair`

Ativa ou desativa os ciclos agendados do serviço WinAutoRepair no dispositivo e define o perfil operacional.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `OperationMode` | REG_DWORD | 1 = Reparo Completo + Limpeza configurada (padrão)<br>2 = Somente Reparo de Integridade (DISM e SFC)<br>3 = Somente Limpeza de Disco<br>4 = Somente Auditoria / Verificação (ScanHealth + VerifyOnly) | 1 | Modo de operação do agente: |


### Execução imediata sob demanda (Token de disparo remoto)

*Intune (en-US):* **Immediate on-demand execution (Remote trigger token)** &nbsp;·&nbsp; *ID:* `WAR_OnDemand` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\OnDemand`

Dispara uma execução única e imediata em toda a frota que recebe esta política assim que o Intune ou a GPO sincronizar, sem alterar o calendário regular.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `RunToken` | REG_SZ | texto (até 128) | (vazio) | Token de execução (altere o valor para disparar um novo ciclo): |
| `Scope` | REG_DWORD | 1 = Ciclo completo conforme as políticas ativas<br>2 = Somente Reparo de Integridade (DISM + SFC)<br>3 = Somente Limpeza de Disco (Cleanmgr + Perfis)<br>4 = Somente Auditoria (DISM ScanHealth + SFC VerifyOnly) | 1 | Escopo da execução sob demanda: |
| `BypassSafeguards` | REG_DWORD | 1 / 0 | 0 | Ignorar salvaguardas de bateria e janela de manutenção nesta execução |


## 02 - Agendamento e Janela de Manutenção


### Calendário de manutenção (frequência, dias e horário)

*Intune (en-US):* **Maintenance schedule (frequency, days and time)** &nbsp;·&nbsp; *ID:* `WAR_Schedule` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Schedule`

Define os dias e o horário local em que a manutenção automática é executada.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Configured` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Frequency` | REG_DWORD | 1 = Diária<br>2 = Semanal (dias marcados abaixo)<br>3 = Quinzenal (a cada 2 semanas nos dias marcados)<br>4 = Mensal por dia do mês (meses curtos = último dia)<br>5 = Mensal por dia da semana (ex.: 3ª Quarta-feira)<br>6 = A cada N horas (intervalo) | 2 | Frequência de execução: |
| `Hour` | REG_DWORD | 0 – 23 | 2 | Hora local (0-23): |
| `Minute` | REG_DWORD | 0 – 59 | 0 | Minuto (0-59): |
| `Sunday` | REG_DWORD | 1 / 0 | 0 | Domingo |
| `Monday` | REG_DWORD | 1 / 0 | 0 | Segunda-feira |
| `Tuesday` | REG_DWORD | 1 / 0 | 0 | Terça-feira |
| `Wednesday` | REG_DWORD | 1 / 0 | 1 (marcado) | Quarta-feira |
| `Thursday` | REG_DWORD | 1 / 0 | 0 | Quinta-feira |
| `Friday` | REG_DWORD | 1 / 0 | 0 | Sexta-feira |
| `Saturday` | REG_DWORD | 1 / 0 | 0 | Sábado |
| `DayOfMonth` | REG_DWORD | 1 – 31 | 15 | Dia do mês (Mensal por dia fixo; meses mais curtos usam o último dia): |
| `MonthlyWeekOrdinal` | REG_DWORD | 1 = 1ª ocorrência do mês<br>2 = 2ª ocorrência do mês<br>3 = 3ª ocorrência do mês<br>4 = 4ª ocorrência do mês<br>5 = Última ocorrência do mês | 3 | Ocorrência no mês (Mensal por dia da semana): |
| `RandomJitterMinutes` | REG_DWORD | 0 – 240 | 30 | Dispersão aleatória máxima (minutos, 0 = desativada): |
| `IntervalHours` | REG_DWORD | 1 – 168 | 24 | Intervalo em horas (frequência "A cada N horas", 1-168): |


### Restringir horário permitido (Janela de Manutenção)

*Intune (en-US):* **Restrict allowed hours (Maintenance Window)** &nbsp;·&nbsp; *ID:* `WAR_MaintenanceWindow` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\MaintenanceWindow`

Quando habilitada, restringe o início da manutenção ao intervalo de horas locais permitido (suporta janelas noturnas que cruzam a meia-noite, como 18h até 07h, ou diurnas, como 11h até 15h).


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `StartHour` | REG_DWORD | 0 – 23 | 18 | Hora inicial permitida (0-23): |
| `EndHour` | REG_DWORD | 0 – 23 | 7 | Hora final permitida (0-23): |
| `ApplyToCatchUpOnly` | REG_DWORD | 1 / 0 | 1 (marcado) | Aplicar restrição de janela apenas às execuções de recuperação atrasadas |


## 03 - Resiliência (Máquina Desligada e Retomada)


### Recuperação de máquina desligada e retomada pós-reinício

*Intune (en-US):* **Powered-off catch-up and post-restart interruption recovery** &nbsp;·&nbsp; *ID:* `WAR_Resilience` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Resilience`

Garante que nenhum ciclo de manutenção seja perdido quando o computador estiver desligado, suspenso ou for reiniciado durante a operação.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `CatchUpIfOff` | REG_DWORD | 1 / 0 | 1 (marcado) | Executar no próximo boot/despertar se a máquina estava desligada ou suspensa no horário |
| `CatchUpMaxAgeDays` | REG_DWORD | 0 – 90 | 30 | Idade máxima do agendamento perdido em dias (0 = sem limite): |
| `ResumeOnInterruption` | REG_DWORD | 1 / 0 | 1 (marcado) | Retomar automaticamente no próximo boot se interrompido por reinício, desligamento ou queda de energia |
| `UseStepCheckpoints` | REG_DWORD | 1 / 0 | 1 (marcado) | Retomar da etapa pendente usando Checkpoint Journal (não repetir etapas já concluídas no ciclo) |
| `BootDelayMinutes` | REG_DWORD | 1 – 120 | 5 | Tempo de espera após ligar/reiniciar antes de iniciar (minutos): |
| `MaxResumeAttempts` | REG_DWORD | 1 – 10 | 3 | Limite máximo de tentativas consecutivas de retomada: |


## 04 - Condições de Energia, Rede e Sistema


### Salvaguardas de energia, rede tarifada, disco e prioridade

*Intune (en-US):* **Power, metered network, disk space and CPU priority safeguards** &nbsp;·&nbsp; *ID:* `WAR_Safeguards` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Safeguards`

Controla as verificações prévias avaliadas antes de iniciar a manutenção para proteger notebooks, conexões celulares e a produtividade do usuário.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Configured` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `RequireAcPower` | REG_DWORD | 1 / 0 | 0 | Exigir tomada (AC) em dispositivos com bateria (sempre aguardar o carregador) |
| `MinBatteryPercent` | REG_DWORD | 0 – 100 | 20 | Carga mínima da bateria (%) quando estiver na bateria (0 = sem mínimo): |
| `PauseOnBatterySaver` | REG_DWORD | 1 / 0 | 0 | Pausar enquanto a Economia de bateria / Economia de energia do Windows estiver ativa |
| `SkipDismOnMeteredNetwork` | REG_DWORD | 1 / 0 | 1 (marcado) | Adiar downloads online do DISM em redes tarifadas (Wi-Fi/Ethernet limitados, hotspot, celular) |
| `MinFreeSpaceGB` | REG_DWORD | 0 – 200 | 2 | Espaço livre mínimo na unidade do sistema para DISM/SFC (GB, 0 = não verificar): |
| `DeferRepairIfRebootPending` | REG_DWORD | 1 / 0 | 1 (marcado) | Adiar DISM/SFC para logo após o próximo boot se houver reinicialização pendente |
| `ProcessPriority` | REG_DWORD | 1 = Abaixo do Normal (recomendado - zero impacto ao usuário)<br>2 = Ociosa / Baixa (mínimo uso de CPU)<br>3 = Normal | 1 | Prioridade de CPU dos processos de manutenção: |
| `MaxCycleMinutes` | REG_DWORD | 30 – 720 | 240 | Tempo limite global de segurança do ciclo (minutos): |


## 05 - Reparo de Integridade (DISM e SFC)


### Estratégia e ordem de execução (Limpeza, DISM e SFC)

*Intune (en-US):* **Execution strategy and order (Cleanup, DISM and SFC)** &nbsp;·&nbsp; *ID:* `WAR_RepairStrategy` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Repair`

Define a sequência coordenada das ferramentas habilitadas no ciclo.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Configured` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `ExecutionOrder` | REG_DWORD | 1 = Limpeza -> DISM -> SFC (recomendado)<br>2 = DISM -> SFC -> Limpeza<br>3 = Inteligente Adaptativo (SFC rápido; DISM + 2º SFC só se necessário)<br>4 = SFC -> DISM -> Limpeza | 1 | Ordem de execução do ciclo: |


### DISM - Verificação e reparo da imagem do Windows

*Intune (en-US):* **DISM - Windows component store check and repair** &nbsp;·&nbsp; *ID:* `WAR_Dism` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\DISM`

Configura a execução silenciosa de dism.exe /Online /Cleanup-Image.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Mode` | REG_DWORD | 1 = CheckHealth (verificação rápida)<br>2 = ScanHealth (varredura completa sem reparo)<br>3 = RestoreHealth (varredura e reparo automático)<br>4 = Inteligente (ScanHealth e RestoreHealth sob demanda) | 3 | Modo de operação do DISM: |
| `RepairSource` | REG_SZ | texto (até 1024) | (vazio) | Fonte de reparo (/Source) opcional (separe múltiplos caminhos com ;): |
| `LimitAccess` | REG_DWORD | 1 / 0 | 0 | Bloquear acesso ao Windows Update (/LimitAccess - usar somente a fonte local acima) |
| `TimeoutMinutes` | REG_DWORD | 10 – 360 | 120 | Tempo limite do DISM (minutos): |


### DISM - Limpeza periódica de componentes substituídos (WinSxS)

*Intune (en-US):* **DISM - Periodic superseded component cleanup (WinSxS)** &nbsp;·&nbsp; *ID:* `WAR_WinSxSCleanup` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\WinSxSCleanup`

Executa dism.exe /Online /Cleanup-Image /StartComponentCleanup para compactar e remover versões antigas substituídas de componentes na pasta C:\Windows\WinSxS.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `ResetBase` | REG_DWORD | 1 / 0 | 0 | Redefinir base (/ResetBase) - impede desinstalar atualizações anteriores |
| `MinIntervalDays` | REG_DWORD | 0 – 180 | 30 | Intervalo mínimo entre limpezas do WinSxS (dias, 0 = todo ciclo): |
| `TimeoutMinutes` | REG_DWORD | 10 – 360 | 90 | Tempo limite da limpeza WinSxS (minutos): |


### SFC - Verificador de Arquivos Protegidos do Sistema

*Intune (en-US):* **SFC - Protected System File Checker** &nbsp;·&nbsp; *ID:* `WAR_Sfc` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\SFC`

Configura a execução silenciosa do System File Checker (sfc.exe).


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Mode` | REG_DWORD | 1 = /scannow (verificar integridade e reparar arquivos)<br>2 = /verifyonly (somente verificar, sem alterar arquivos) | 1 | Modo de operação do SFC: |
| `RetryAfterDism` | REG_DWORD | 1 / 0 | 1 (marcado) | Escalonar para DISM /RestoreHealth e repetir o SFC se houver corrupção não reparada |
| `TimeoutMinutes` | REG_DWORD | 10 – 240 | 90 | Tempo limite do SFC (minutos): |


## 06 - Limpeza de Disco Silenciosa (Cleanmgr)


### Limpeza de Disco (cleanmgr) - Seleção de arquivos do sistema

*Intune (en-US):* **Disk Cleanup (cleanmgr) - System files selection** &nbsp;·&nbsp; *ID:* `WAR_Cleanmgr` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Cleanmgr`

Executa o utilitário nativo Limpeza de Disco do Windows (cleanmgr.exe /sagerun:4242) de forma 100% silenciosa na Sessão 0 (SYSTEM), permitindo marcar exatamente as mesmas categorias exibidas em "Limpeza de Disco -> Limpar arquivos do sistema".


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `TemporarySetupFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos temporários de instalação |
| `DownloadedProgramFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de programas baixados |
| `InternetCacheFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de Internet temporários |
| `WindowsErrorReporting` | REG_DWORD | 1 / 0 | 1 (marcado) | Relatórios de erros do Windows e diagnósticos de comentários |
| `DeliveryOptimization` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de Otimização de Entrega |
| `TemporaryFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos temporários |
| `ThumbnailCache` | REG_DWORD | 1 / 0 | 1 (marcado) | Miniaturas |
| `DirectXShaderCache` | REG_DWORD | 1 / 0 | 1 (marcado) | Cache de Sombreador DirectX |
| `WindowsDefender` | REG_DWORD | 1 / 0 | 1 (marcado) | Microsoft Defender Antivírus (arquivos não críticos) |
| `SetupLogFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de log de instalação e atualização do Windows |
| `MemoryDumps` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de despejo de memória de erros do sistema (dump e minidump) |
| `OldChkDskFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos antigos do ChkDsk |
| `RetailDemo` | REG_DWORD | 1 / 0 | 1 (marcado) | Conteúdo offline do modo de demonstração (RetailDemo) |
| `ActiveSetupTemp` | REG_DWORD | 1 / 0 | 1 (marcado) | Pastas temporárias do Active Setup |
| `BranchCache` | REG_DWORD | 1 / 0 | 1 (marcado) | BranchCache |
| `FeedbackHub` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de log do Hub de Comentários |
| `DiagnosticDataViewer` | REG_DWORD | 1 / 0 | 1 (marcado) | Banco de dados do Visualizador de Dados de Diagnóstico |
| `OfflinePages` | REG_DWORD | 1 / 0 | 1 (marcado) | Páginas da Web offline |
| `TemporarySyncFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de sincronização temporários |
| `ContentIndexer` | REG_DWORD | 1 / 0 | 0 | Arquivos antigos do Indexador de Conteúdo |
| `UpdateCleanup` | REG_DWORD | 1 / 0 | 1 (marcado) | Limpeza de atualizações do Windows |
| `RecycleBin` | REG_DWORD | 1 / 0 | 0 | Lixeira (perfil SYSTEM - para todos os usuários utilize a Limpeza multiusuário) |
| `DeviceDriverPackages` | REG_DWORD | 1 / 0 | 0 | Pacotes de drivers de dispositivo antigos |
| `LanguagePacks` | REG_DWORD | 1 / 0 | 0 | Recursos de idioma não utilizados |
| `UserFileVersions` | REG_DWORD | 1 / 0 | 0 | Versões de arquivos de usuário (Histórico de Arquivos) |
| `UpgradeDiscardedFiles` | REG_DWORD | 1 / 0 | 0 | Arquivos descartados da atualização do Windows (CUIDADO: irreversível) |
| `WindowsESDFiles` | REG_DWORD | 1 / 0 | 0 | Arquivos de instalação ESD do Windows (CUIDADO: afeta Redefinir o PC) |
| `PreviousInstallations` | REG_DWORD | 1 / 0 | 0 | Instalações anteriores do Windows - Windows.old (CUIDADO: impede rollback) |
| `TimeoutMinutes` | REG_DWORD | 5 – 240 | 60 | Tempo limite da Limpeza de Disco (minutos): |


### Limpeza multiusuário de perfis e caches do sistema

*Intune (en-US):* **Multi-user profile and system cache cleanup** &nbsp;·&nbsp; *ID:* `WAR_ProfileCleanup` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\ProfileCleanup`

Complementa o cleanmgr (que, ao rodar como SYSTEM, enxerga apenas o perfil de sistema nas categorias por usuário) realizando higienização segura com filtro de idade mínima.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `RecycleBinAllUsers` | REG_DWORD | 1 / 0 | 0 | Limpar a Lixeira de todos os usuários (todas as unidades fixas) |
| `RecycleBinMinAgeDays` | REG_DWORD | 0 – 365 | 30 | Excluir itens da Lixeira com mais de (dias, 0 = esvaziar tudo): |
| `UserTempAllProfiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Limpar pasta Temp (AppData\Local\Temp) de todos os perfis de usuário |
| `WindowsTemp` | REG_DWORD | 1 / 0 | 1 (marcado) | Limpar pasta C:\Windows\Temp |
| `TempMinAgeDays` | REG_DWORD | 1 – 365 | 7 | Excluir arquivos temporários sem modificação há mais de (dias): |
| `SoftwareDistributionCache` | REG_DWORD | 1 / 0 | 0 | Limpar pacotes antigos em C:\Windows\SoftwareDistribution\Download |
| `SoftwareDistributionAgeDays` | REG_DWORD | 7 – 365 | 30 | Idade mínima dos pacotes em SoftwareDistribution\Download (dias): |


## 07 - Logs no Intune (IME) e Pós-Execução


### Logs na pasta do Intune (CMTrace), JSON e Eventos do Windows

*Intune (en-US):* **Intune (IME) folder logs (CMTrace), JSON telemetry and Event Log** &nbsp;·&nbsp; *ID:* `WAR_Logging` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Logging`

Configura a gravação de logs e telemetria local de execução.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Configured` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Level` | REG_DWORD | 1 = Normal (recomendado)<br>2 = Detalhado / Verbose (inclui saída completa de console) | 1 | Nível de detalhamento do log: |
| `MaxLogSizeMB` | REG_DWORD | 1 – 50 | 5 | Tamanho máximo antes da rotação (MB): |
| `MaxLogArchives` | REG_DWORD | 1 – 10 | 4 | Quantidade de arquivos históricos mantidos: |
| `WriteEventLog` | REG_DWORD | 1 / 0 | 1 (marcado) | Registrar eventos no Log de Eventos do Windows (Aplicativo / WinAutoRepair) |
| `ExportSfcCbsLog` | REG_DWORD | 1 / 0 | 1 (marcado) | Exportar extrato [SR] do CBS.log para WinAutoRepair-SFC.log |
| `ExportDismLog` | REG_DWORD | 1 / 0 | 1 (marcado) | Exportar log detalhado da sessão DISM para WinAutoRepair-DISM.log |
| `ExportJsonSummary` | REG_DWORD | 1 / 0 | 1 (marcado) | Exportar relatório estruturado JSON para WinAutoRepair-Summary.json |
| `CustomLogDirectory` | REG_SZ | texto (até 260) | (vazio) | Pasta de logs personalizada (em branco = pasta oficial do Intune IME): |


### Reinicialização controlada pós-reparo

*Intune (en-US):* **Controlled post-repair restart** &nbsp;·&nbsp; *ID:* `WAR_Reboot` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Reboot`

Define o comportamento caso o DISM ou o SFC sinalize que uma reinicialização é necessária para concluir a substituição de arquivos protegidos em uso.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Configured` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Behavior` | REG_DWORD | 0 = Nunca reiniciar (somente registrar no log)<br>1 = Reiniciar somente se nenhum usuário estiver conectado<br>2 = Reiniciar com aviso e contagem regressiva | 0 | Ação quando o reparo exigir reinicialização: |
| `CountdownMinutes` | REG_DWORD | 5 – 1440 | 30 | Contagem regressiva antes de reiniciar (minutos): |
| `CustomMessage` | REG_SZ | texto (até 400) | (vazio) | Mensagem personalizada exibida ao usuário (opcional): |


## 08 - Autoatualização do Agente (MSI)


### Autoatualização do agente (WinAutoRepair.msi)

*Intune (en-US):* **Agent self-update (WinAutoRepair.msi)** &nbsp;·&nbsp; *ID:* `WAR_SelfUpdate` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\SelfUpdate`

Permite que o serviço WinAutoRepair se mantenha atualizado instalando versões mais novas do WinAutoRepair.msi em agenda própria - sem novo upload de aplicativo no Intune nem alteração de GPO.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Mode` | REG_DWORD | 1 = Baixar, validar e instalar automaticamente (recomendado)<br>2 = Somente verificar e informar (log + evento 1030, sem instalar) | 1 | Modo da autoatualização: |
| `SourceType` | REG_DWORD | 1 = GitHub Releases (repositório oficial ou dono/repositório)<br>2 = URL HTTPS (.msi direto ou manifesto JSON)<br>3 = Compartilhamento de rede ou caminho local (UNC) | 1 | Tipo de origem: |
| `Source` | REG_SZ | texto (até 1024) | (vazio) | Origem (em branco = GitHub oficial; dono/repositório; https://... .msi ou .json; \\servidor\share\pasta): |
| `Channel` | REG_DWORD | 1 = Somente versões estáveis<br>2 = Estáveis e pré-lançamentos | 1 | Canal (somente GitHub): |
| `TargetVersion` | REG_SZ | texto (até 32) | (vazio) | Fixar versão (em branco = mais recente, ex.: 2.1.0): |
| `ExpectedSha256` | REG_SZ | texto (até 64) | (vazio) | SHA-256 esperado do MSI (opcional, 64 caracteres hexadecimais): |
| `RequireSignature` | REG_DWORD | 1 / 0 | 0 | Exigir assinatura Authenticode válida |
| `SignerThumbprint` | REG_SZ | texto (até 64) | (vazio) | Thumbprint do certificado do assinante (opcional, SHA-1): |
| `ProxyUrl` | REG_SZ | texto (até 512) | (vazio) | URL do proxy (em branco = proxy da máquina, ex.: http://proxy:8080): |
| `RespectSafeguards` | REG_DWORD | 1 / 0 | 1 (marcado) | Respeitar as condições de energia da política 04 (bateria / tomada) |
| `DeferOnMeteredNetwork` | REG_DWORD | 1 / 0 | 0 | Adiar em redes tarifadas (celular, hotspot, Wi-Fi limitado) |
| `CatchUpIfMissed` | REG_DWORD | 1 / 0 | 1 (marcado) | Recuperar no próximo boot/retomada se o dispositivo estava desligado no horário |


### Agenda da autoatualização (frequência, dias e horário)

*Intune (en-US):* **Self-update schedule (frequency, days and time)** &nbsp;·&nbsp; *ID:* `WAR_SelfUpdateSchedule` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\SelfUpdate\Schedule`

Define quando o agente verifica (e instala) novas versões do WinAutoRepair.msi. Usada somente quando a política "Autoatualização do agente" está Habilitada.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Configured` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Frequency` | REG_DWORD | 1 = Diária<br>2 = Semanal (dias marcados abaixo)<br>3 = Quinzenal (a cada 2 semanas nos dias marcados)<br>4 = Mensal por dia do mês (meses curtos = último dia)<br>5 = Mensal por dia da semana (ex.: 3ª Quarta-feira)<br>6 = A cada N horas (intervalo) | 2 | Frequência de execução: |
| `Hour` | REG_DWORD | 0 – 23 | 12 | Hora local (0-23): |
| `Minute` | REG_DWORD | 0 – 59 | 0 | Minuto (0-59): |
| `Sunday` | REG_DWORD | 1 / 0 | 0 | Domingo |
| `Monday` | REG_DWORD | 1 / 0 | 0 | Segunda-feira |
| `Tuesday` | REG_DWORD | 1 / 0 | 1 (marcado) | Terça-feira |
| `Wednesday` | REG_DWORD | 1 / 0 | 0 | Quarta-feira |
| `Thursday` | REG_DWORD | 1 / 0 | 0 | Quinta-feira |
| `Friday` | REG_DWORD | 1 / 0 | 0 | Sexta-feira |
| `Saturday` | REG_DWORD | 1 / 0 | 0 | Sábado |
| `DayOfMonth` | REG_DWORD | 1 – 31 | 1 | Dia do mês (Mensal por dia fixo; meses mais curtos usam o último dia): |
| `MonthlyWeekOrdinal` | REG_DWORD | 1 = 1ª ocorrência do mês<br>2 = 2ª ocorrência do mês<br>3 = 3ª ocorrência do mês<br>4 = 4ª ocorrência do mês<br>5 = Última ocorrência do mês | 2 | Ocorrência no mês (Mensal por dia da semana): |
| `RandomJitterMinutes` | REG_DWORD | 0 – 240 | 120 | Dispersão aleatória máxima (minutos, 0 = desativada): |
| `IntervalHours` | REG_DWORD | 1 – 168 | 24 | Intervalo em horas (frequência "A cada N horas", 1-168): |

