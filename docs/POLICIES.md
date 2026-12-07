# Referência das políticas (ADMX/ADML)

> Gerado automaticamente por `tools/New-PolicyReference.py` a partir de `ADMX/WinAutoRepair.admx` e `ADMX/pt-BR/WinAutoRepair.adml`.

Todas as políticas ficam em **Configuração do Computador > Modelos Administrativos > WinAutoRepair (SFC, DISM e Limpeza de Disco)** e gravam em `HKLM\Software\Policies\WinAutoRepair`.

No Intune elas aparecem com os textos em inglês (o Intune aceita somente ADML en-US); o nome em inglês de cada política está indicado abaixo.

**Convenção:** *Não configurada* = valor padrão do mecanismo. *Desabilitada* = remove os valores (para DISM, SFC, Limpeza de Disco e Limpeza estendida: desliga a etapa).


## 01 - Geral


### Habilitar a manutenção automática do WinAutoRepair

*Intune (en-US):* **Enable WinAutoRepair automatic maintenance** &nbsp;·&nbsp; *ID:* `WAR_Enable` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair`

Liga ou desliga toda a solução.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |


### Executar a manutenção agora (token de execução sob demanda)

*Intune (en-US):* **Run maintenance now (on-demand run token)** &nbsp;·&nbsp; *ID:* `WAR_RunNow` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair`

Permite disparar uma execução imediata e única em todos os dispositivos que recebem esta política, sem alterar o agendamento.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `RunNowToken` | REG_SZ | texto (até 128) | (vazio) | Token (altere o valor para disparar uma nova execução): |


## 02 - Agendamento e resiliência


### Agendamento da manutenção (dias e horário)

*Intune (en-US):* **Maintenance schedule (days and time)** &nbsp;·&nbsp; *ID:* `WAR_Schedule` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Schedule`

Define quando a manutenção (DISM, SFC e Limpeza de Disco) será executada.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Frequency` | REG_DWORD | 1 = Diária<br>2 = Semanal (dias marcados abaixo)<br>3 = Mensal (dia do mês abaixo) | 2 | Frequência: |
| `Hour` | REG_DWORD | 0 – 23 | 12 | Hora (0-23): |
| `Minute` | REG_DWORD | 0 – 59 | 0 | Minuto (0-59): |
| `Sunday` | REG_DWORD | 1 / 0 | 0 | Domingo |
| `Monday` | REG_DWORD | 1 / 0 | 0 | Segunda-feira |
| `Tuesday` | REG_DWORD | 1 / 0 | 0 | Terça-feira |
| `Wednesday` | REG_DWORD | 1 / 0 | 1 (marcado) | Quarta-feira |
| `Thursday` | REG_DWORD | 1 / 0 | 0 | Quinta-feira |
| `Friday` | REG_DWORD | 1 / 0 | 0 | Sexta-feira |
| `Saturday` | REG_DWORD | 1 / 0 | 0 | Sábado |
| `DayOfMonth` | REG_DWORD | 1 – 31 | 1 | Dia do mês (frequência Mensal; 29-31 = último dia): |
| `RandomDelayMinutes` | REG_DWORD | 0 – 240 | 30 | Atraso aleatório máximo (minutos, 0 = desativado): |


### Execução perdida, interrompida ou com o dispositivo desligado

*Intune (en-US):* **Missed, interrupted or powered-off runs** &nbsp;·&nbsp; *ID:* `WAR_Resilience` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Resilience`

Garante que a manutenção não seja perdida.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `RunIfMissed` | REG_DWORD | 1 / 0 | 1 (marcado) | Executar na próxima inicialização/ligação se o horário for perdido (dispositivo desligado, em suspensão ou sem condições) |
| `ResumeAfterInterruption` | REG_DWORD | 1 / 0 | 1 (marcado) | Executar novamente na próxima inicialização se a execução for interrompida (reinício, desligamento ou queda de energia) |
| `StartupDelayMinutes` | REG_DWORD | 1 – 120 | 10 | Atraso após a inicialização/retomada (minutos): |
| `MaxResumeAttempts` | REG_DWORD | 1 – 10 | 3 | Número máximo de tentativas de retomada: |
| `WakeToRun` | REG_DWORD | 1 / 0 | 0 | Ativar o computador da suspensão para executar no horário agendado |


### Condições de execução (energia, espaço e tempo máximo)

*Intune (en-US):* **Run conditions (power, disk space and maximum time)** &nbsp;·&nbsp; *ID:* `WAR_Conditions` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Conditions`

Define as condições necessárias para iniciar a manutenção. Quando uma condição não é atendida, a execução é adiada (não perdida) e tentada novamente quando a condição for satisfeita.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `AllowOnBattery` | REG_DWORD | 1 / 0 | 0 | Permitir execução na bateria |
| `MinBatteryPercent` | REG_DWORD | 0 – 100 | 40 | Bateria mínima (%) quando permitido na bateria: |
| `MinFreeSpaceGB` | REG_DWORD | 0 – 200 | 2 | Espaço livre mínimo na unidade do sistema (GB, 0 = não verificar): |
| `MaxRuntimeHours` | REG_DWORD | 1 – 24 | 4 | Tempo máximo de execução (horas): |
| `DeferIfRebootPending` | REG_DWORD | 1 / 0 | 1 (marcado) | Adiar DISM/SFC para depois da próxima reinicialização se houver reinicialização pendente |


## 03 - Reparo (DISM e SFC)


### Sequência de reparo (DISM e SFC)

*Intune (en-US):* **Repair sequence (DISM and SFC)** &nbsp;·&nbsp; *ID:* `WAR_RepairOrder` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Repair`

Define a ordem de execução do DISM e do SFC (somente das ferramentas habilitadas).


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Order` | REG_DWORD | 1 = DISM e depois SFC (recomendado)<br>2 = SFC e depois DISM<br>3 = Inteligente: SFC, e se houver falha, DISM /RestoreHealth + SFC | 1 | Sequência: |


### DISM - Verificar e reparar a imagem do Windows

*Intune (en-US):* **DISM - Check and repair the Windows image** &nbsp;·&nbsp; *ID:* `WAR_Dism` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\DISM`

Configura a execução de DISM /Online /Cleanup-Image.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Mode` | REG_DWORD | 1 = CheckHealth (rápido, somente verificar)<br>2 = ScanHealth (verificação completa, sem reparo)<br>3 = RestoreHealth (verificar e reparar)<br>4 = Inteligente (ScanHealth e RestoreHealth somente se necessário) | 3 | Modo do DISM: |
| `Source` | REG_SZ | texto (até 1024) | (vazio) | Fonte de reparo (/Source) - opcional: |
| `LimitAccess` | REG_DWORD | 1 / 0 | 0 | Usar somente a fonte informada (/LimitAccess - não consultar Windows Update) |
| `TimeoutMinutes` | REG_DWORD | 10 – 600 | 120 | Tempo limite (minutos): |


### DISM - Limpeza do repositório de componentes (WinSxS)

*Intune (en-US):* **DISM - Component store cleanup (WinSxS)** &nbsp;·&nbsp; *ID:* `WAR_DismComponentCleanup` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\ComponentCleanup`

Executa DISM /Online /Cleanup-Image /StartComponentCleanup após o reparo, removendo versões substituídas de componentes e liberando espaço em C:\Windows\WinSxS.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `ResetBase` | REG_DWORD | 1 / 0 | 0 | Redefinir base (/ResetBase) - atualizações atuais não poderão ser desinstaladas |
| `TimeoutMinutes` | REG_DWORD | 10 – 600 | 90 | Tempo limite (minutos): |


### SFC - Verificador de Arquivos do Sistema

*Intune (en-US):* **SFC - System File Checker** &nbsp;·&nbsp; *ID:* `WAR_Sfc` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\SFC`

Configura a execução do System File Checker (sfc.exe).


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `Mode` | REG_DWORD | 1 = /scannow (verificar e reparar)<br>2 = /verifyonly (somente verificar) | 1 | Modo do SFC: |
| `TimeoutMinutes` | REG_DWORD | 10 – 300 | 90 | Tempo limite (minutos): |


## 04 - Limpeza de Disco


### Limpeza de Disco (cleanmgr) - Selecionar arquivos a excluir

*Intune (en-US):* **Disk Cleanup (cleanmgr) - Select files to delete** &nbsp;·&nbsp; *ID:* `WAR_Cleanmgr` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Cleanmgr`

Executa a Limpeza de Disco do Windows de forma silenciosa (cleanmgr.exe /sagerun) como SYSTEM, com os mesmos itens exibidos na janela "Limpeza de Disco" > "Limpar arquivos do sistema". Marque os itens que devem ser limpos, exatamente como faria na janela.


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
| `SetupLogFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de log de instalação e de atualização do Windows |
| `MemoryDumps` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de despejo de memória de erros do sistema (dump e minidump) |
| `OldChkDskFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos antigos do ChkDsk |
| `RetailDemo` | REG_DWORD | 1 / 0 | 1 (marcado) | Conteúdo offline do modo de demonstração (RetailDemo) |
| `ActiveSetupTemp` | REG_DWORD | 1 / 0 | 1 (marcado) | Pastas temporárias do Active Setup |
| `BranchCache` | REG_DWORD | 1 / 0 | 1 (marcado) | BranchCache |
| `FeedbackHub` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de log do Hub de Comentários |
| `DiagnosticDataViewer` | REG_DWORD | 1 / 0 | 1 (marcado) | Banco de dados do Visualizador de Dados de Diagnóstico |
| `OfflinePages` | REG_DWORD | 1 / 0 | 1 (marcado) | Páginas offline |
| `TemporarySyncFiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Arquivos de sincronização temporários |
| `ContentIndexer` | REG_DWORD | 1 / 0 | 0 | Arquivos antigos do Indexador de Conteúdo |
| `UpdateCleanup` | REG_DWORD | 1 / 0 | 1 (marcado) | Limpeza de atualizações do Windows |
| `RecycleBin` | REG_DWORD | 1 / 0 | 0 | Lixeira (perfil do sistema - para todos os usuários use a Limpeza estendida) |
| `DeviceDriverPackages` | REG_DWORD | 1 / 0 | 0 | Pacotes de driver de dispositivo antigos |
| `LanguagePacks` | REG_DWORD | 1 / 0 | 0 | Recursos de idioma não utilizados |
| `UserFileVersions` | REG_DWORD | 1 / 0 | 0 | Versões de arquivos de usuário (Histórico de Arquivos) |
| `UpgradeDiscardedFiles` | REG_DWORD | 1 / 0 | 0 | Arquivos descartados da atualização do Windows (CUIDADO) |
| `WindowsESDFiles` | REG_DWORD | 1 / 0 | 0 | Arquivos de instalação ESD do Windows (CUIDADO: impede Redefinir o PC com essa fonte) |
| `PreviousInstallations` | REG_DWORD | 1 / 0 | 0 | Instalações anteriores do Windows - Windows.old (CUIDADO: impede reverter a atualização) |
| `TimeoutMinutes` | REG_DWORD | 5 – 240 | 60 | Tempo limite da Limpeza de Disco (minutos): |


### Limpeza estendida (Lixeira e Temp de todos os usuários)

*Intune (en-US):* **Extended cleanup (Recycle Bin and Temp of all users)** &nbsp;·&nbsp; *ID:* `WAR_ExtendedCleanup` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\ExtendedCleanup`

Complementa a Limpeza de Disco com limpezas que o cleanmgr não alcança quando executado como SYSTEM.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Enabled` | REG_DWORD | 1 = Habilitada, 0 = Desabilitada | — | Estado da política |
| `RecycleBinAllUsers` | REG_DWORD | 1 / 0 | 0 | Esvaziar a Lixeira de todos os usuários (todas as unidades fixas) |
| `RecycleBinAgeDays` | REG_DWORD | 0 – 365 | 30 | Somente itens excluídos há mais de (dias, 0 = todos): |
| `UserTempAllProfiles` | REG_DWORD | 1 / 0 | 1 (marcado) | Limpar a pasta Temp de todos os perfis de usuário |
| `WindowsTemp` | REG_DWORD | 1 / 0 | 1 (marcado) | Limpar C:\Windows\Temp |
| `TempAgeDays` | REG_DWORD | 1 – 365 | 7 | Somente arquivos temporários não modificados há mais de (dias): |


## 05 - Logs e reinicialização


### Logs de execução

*Intune (en-US):* **Execution logs** &nbsp;·&nbsp; *ID:* `WAR_Logging` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Logging`

Configura os logs do WinAutoRepair.


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Level` | REG_DWORD | 1 = Normal<br>2 = Detalhado | 1 | Nível de log: |
| `MaxLogSizeMB` | REG_DWORD | 1 – 50 | 5 | Tamanho máximo do log (MB): |
| `LogArchives` | REG_DWORD | 0 – 10 | 3 | Arquivos de histórico mantidos: |
| `EventLog` | REG_DWORD | 1 / 0 | 1 (marcado) | Gravar o resultado no Log de Eventos do Windows (Aplicativo, origem WinAutoRepair) |
| `CollectSfcDetails` | REG_DWORD | 1 / 0 | 1 (marcado) | Copiar as linhas [SR] do CBS.log para WinAutoRepair-SFC.log |
| `CollectDismLog` | REG_DWORD | 1 / 0 | 1 (marcado) | Gravar o log detalhado do DISM em WinAutoRepair-DISM.log |
| `LogDirectory` | REG_SZ | texto (até 260) | (vazio) | Pasta de logs (em branco = pasta de logs do Intune): |


### Reinicialização após o reparo

*Intune (en-US):* **Restart after repair** &nbsp;·&nbsp; *ID:* `WAR_Reboot` &nbsp;·&nbsp; *Chave:* `HKLM\Software\Policies\WinAutoRepair\Reboot`

Define o que fazer quando o DISM ou o SFC indicarem que é necessário reiniciar para concluir o reparo (código 3010 ou reinicialização pendente).


| Valor | Tipo | Valores | Padrão | Opção |
|---|---|---|---|---|
| `Behavior` | REG_DWORD | 0 = Não reiniciar (somente registrar)<br>1 = Reiniciar somente se nenhum usuário estiver conectado<br>2 = Reiniciar com aviso (contagem regressiva) | 0 | Quando for necessário reiniciar: |
| `CountdownMinutes` | REG_DWORD | 5 – 1440 | 30 | Tempo de aviso antes de reiniciar (minutos): |
| `Message` | REG_SZ | texto (até 400) | (vazio) | Mensagem exibida ao usuário (opcional): |

