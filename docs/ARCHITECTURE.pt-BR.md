# Arquitetura técnica — Intune-WinAutoRepair 2.1

[English](ARCHITECTURE.md) · **Português (Brasil)**

Este documento explica como o agente é construído e por quê: o instalador, o serviço, a máquina de estados de agendamento e checkpoints, a barreira de energia (power gate) e o pipeline de autoatualização introduzido na 2.1.

---

## Por que um serviço MSI nativo em vez de um script do PowerShell?

As políticas ADMX/ADML são declarativas: a *Policy CSP* do Intune ou o cliente de Política de Grupo apenas grava valores em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Algo residente no dispositivo precisa ler esses valores e executar `dism.exe`, `sfc.exe` e `cleanmgr.exe`.

Agentes baseados em script (`.ps1` + tarefas agendadas) são frágeis em ambientes com hardening:

1. **`ExecutionPolicy` (`AllSigned`/`Restricted`), AppLocker e WDAC** (*Constrained Language Mode*) os bloqueiam ou degradam.
2. **Falsos positivos de EDR/antivírus** quando `powershell.exe -WindowStyle Hidden -ExecutionPolicy Bypass` é iniciado repetidamente.
3. **Latência e adulteração**: tarefas agendadas de hora em hora descobrem tarde as alterações de política, e qualquer pessoa pode excluir uma tarefa no `taskschd.msc`.

Por isso, o agente é um **serviço compilado de 64 bits** (`WinAutoRepair.exe`, C# em **.NET Framework 4.8**, nativo no Windows 10 1903+, Windows 11 e Windows Server 2022+, e instalável no Server 2016/2019) distribuído como um **pacote transacional do Windows Installer** (`WinAutoRepair.msi`, WiX Toolset v5). Nenhum PowerShell é executado durante a manutenção.

---

## Componentes

```mermaid
flowchart TB
    subgraph Management["Plano de gerenciamento"]
        INT["Microsoft Intune<br/>ADMX importado + aplicativo Win32 (.intunewin)"]
        GPO["GPO do Active Directory<br/>ADMX no Central Store + Instalação de Software"]
        SRC["Origem da atualização (2.1)<br/>GitHub Releases · HTTPS · UNC"]
    end

    subgraph Endpoint["Dispositivo Windows — Sessão 0, NT AUTHORITY\\SYSTEM"]
        MSI["Windows Installer<br/>WinAutoRepair.msi · MajorUpgrade · rollback"]
        REG_POL[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair<br/>16 políticas · 8 categorias")]
        SVC["Serviço WinAutoRepair<br/>WinAutoRepair.exe (x64, net48)<br/>início automático atrasado · recuperação do SCM"]
        ORCH["MaintenanceOrchestrator<br/>agenda · janela · PowerGate · salvaguardas"]
        SUM["SelfUpdateManager (2.1)<br/>agendar · resolver · verificar · instalar · reconciliar"]
        CHK[("HKLM\\SOFTWARE\\WinAutoRepair<br/>estado · diário de checkpoints · estado da autoatualização")]
        TOOLS["Processos filhos (Abaixo do Normal)<br/>dism.exe · sfc.exe · cleanmgr.exe /sagerun:4242"]
        LOGS["Pasta de logs do IME<br/>WinAutoRepair.log · DISM · SFC · Summary.json · SelfUpdate-msiexec.log"]
        EV["Log de Eventos: Aplicativo / WinAutoRepair<br/>1000–1034"]
    end

    INT -->|entrega| MSI
    GPO -->|atribui| MSI
    INT -->|Policy CSP| REG_POL
    GPO -->|Registry.pol| REG_POL
    MSI -->|ServiceInstall| SVC
    REG_POL ==>|RegNotifyChangeKeyValue < 1 s| SVC
    SVC --> ORCH
    SVC --> SUM
    ORCH <--> CHK
    SUM <--> CHK
    ORCH --> TOOLS --> LOGS
    ORCH --> EV
    SUM --> EV
    SUM -.->|HTTPS / SMB| SRC
    SUM -.->|msiexec /i /qn| MSI
```

### Mapa do código

| Caminho | Responsabilidade |
|---|---|
| `src/WinAutoRepair.Agent/WinAutoRepairService.cs` | Host `ServiceBase`: loop do worker, `RegNotifyChangeKeyValue`, eventos de energia/desligamento, comandos personalizados do SCM (`128` disparar, `129` recarregar política, `130` autoatualizar agora). |
| `src/WinAutoRepair.Agent/Program.cs` | CLI (`status`, `policy`, `trigger`, `run`, `update`, `version`, `cleanup-uninstall`). |
| `src/WinAutoRepair.Core/PolicyModel.cs` | Esquema de políticas (fonte única para nomes de registro, padrões e intervalos), `PolicyLoader`, fingerprint do agendamento. |
| `src/WinAutoRepair.Core/ScheduleCalculator.cs` | Cálculo das ocorrências para as seis frequências, jitter determinístico, janela de manutenção. |
| `src/WinAutoRepair.Core/MaintenanceOrchestrator.cs` | Avaliação do ciclo, `PowerGate`, checkpoints, registro de adiamentos, relatório de status. |
| `src/WinAutoRepair.Core/ToolRunners.cs` | Executores de DISM/SFC/cleanmgr, análise do `CBS.log`, sondas de energia e de rede tarifada. |
| `src/WinAutoRepair.Core/SelfUpdate.cs` | Lógica de autoatualização independente de plataforma: resolução do feed, análise de versão/checksum, máquina de estados. |
| `src/WinAutoRepair.Core/SelfUpdatePlatform.cs` | Implementações para Windows: transporte HTTP/UNC, leitor de `msi.dll`, `WinVerifyTrust`, ACL de pasta segura, inicializador do `msiexec`. |
| `src/WinAutoRepair.Core/StateStore.cs`, `Logging.cs` | Estado atômico no registro; log CMTrace, resumo JSON, Log de Eventos. |
| `installer/Package.wxs` | Autoria do MSI. |
| `ADMX/` | Modelos (`.admx`, `.adml` `en-US` e `pt-BR`), verificados contra `PolicyLoader.Schema` por testes unitários. |

---

## Ciclo de vida do instalador (`WinAutoRepair.msi`)

| Aspecto | Implementação (`installer/Package.wxs`, WiX v5) |
|---|---|
| **Arquitetura** | x64 nativo (`ProgramFiles64Folder\WinAutoRepair`), arquivo único com CAB incorporado, codepage 1252. |
| **Versão** | Fonte única: `Directory.Build.props` → assemblies, `ProductVersion` do MSI, manifesto de atualização. Os testes unitários falham se `WarConstants.Version`, o MSI ou o `Detect-WinAutoRepair.ps1` divergirem. |
| **Condições de inicialização** | Windows de 64 bits 8.1 / Server 2012 R2 ou posterior (`VersionNT64 >= 603`) e .NET Framework 4.8 (`Release >= 528040`). Ignoradas em manutenção/desinstalação (`Installed OR …`). |
| **Serviço** | `ServiceInstall` + `ServiceControl`: `LocalSystem`, início automático **com início atrasado** (`ServiceConfig DelayedAutoStart`), parada e remoção limpas. |
| **Recuperação do SCM** | `util:ServiceConfig`: reinicia após 60 s na primeira, na segunda e nas falhas seguintes. |
| **Atualizações** | `UpgradeCode` fixo `7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201`, `MajorUpgrade` (downgrades bloqueados; a mesma versão é um reparo, não uma atualização). O estado em `HKLM\SOFTWARE\WinAutoRepair` e os logs do IME são preservados. |
| **ADMX local** | Sempre copiado para `C:\Program Files\WinAutoRepair\PolicyDefinitions`; com `INSTALL_LOCAL_ADMX=1`, também para `C:\Windows\PolicyDefinitions`. A escolha é armazenada (`InstallLocalAdmx`) e reutilizada em atualizações posteriores, inclusive nas autoatualizações. |
| **Desinstalação limpa** | `WinAutoRepair.exe cleanup-uninstall` é executado somente quando `REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE`: remove `StateFlags4242` de `VolumeCaches`, `HKLM\SOFTWARE\WinAutoRepair` e `%ProgramData%\WinAutoRepair`, grava o evento `1021` e mantém os logs históricos na pasta do IME (a própria pasta é um componente permanente e nunca é removida). |
| **Desinstalação pelo Intune** | `Intune/Win32App/Uninstall-WinAutoRepair.ps1` enumera os produtos relacionados pelo `UpgradeCode` e remove cada um deles, porque o `ProductCode` muda a cada versão (e, portanto, após uma autoatualização). |

---

## Modelo de agendamento

O agendamento (`Schedule\*` para manutenção, `SelfUpdate\Schedule\*` para autoatualização) é transformado em uma sequência de **ocorrências** no horário local:

| Frequência | Regra de ocorrência |
|---|---|
| Diária | Todos os dias em `TimeOfDay`. |
| Semanal | Dias da semana selecionados em `TimeOfDay`. |
| Quinzenal | Dias da semana selecionados, a cada duas semanas ISO. |
| Mensal por dia do mês | `min(DayOfMonth, dias do mês)` em `TimeOfDay`. |
| Mensal por dia da semana | 1º–4º ou último dia da semana selecionado do mês. |
| A cada N horas (2.1) | `TimeOfDay + k × N` horas, ancorado em 2024-01-01 para que a grade seja estável entre reinicializações. |

Propriedades principais:

- **Jitter determinístico.** `GetDeterministicJitterMinutes(machineName, occurrence, max)` calcula o hash do nome do dispositivo e da ocorrência; assim, um dispositivo sempre recebe o mesmo deslocamento para a mesma ocorrência (sem deriva após reinicializações), enquanto a frota se distribui de maneira uniforme pela janela de jitter.
- **Marcador de cobertura.** `LastCoveredOccurrenceUtc` avança de forma monotônica. Uma ocorrência é executada no máximo uma vez, mesmo que o serviço seja reiniciado.
- **Fingerprint.** Um hash das configurações de agendamento é armazenado. Quando o administrador altera o agendamento, o agente recria a linha de base em vez de executar todas as ocorrências "perdidas" do novo agendamento. O formato de fingerprint da 2.0 é preservado para as cinco primeiras frequências, portanto atualizar para a 2.1 não recria a linha de base dos agendamentos existentes.
- **Recuperação (catch-up).** Se o dispositivo estava desligado ou em suspensão na ocorrência, o ciclo é executado após `BootDelayMinutes` no próximo boot/retomada, desde que a ocorrência seja mais recente que `CatchUpMaxAgeDays`.

---

## Barreira de energia (power gate) e salvaguardas

`PowerGate.Evaluate(SafeguardsPolicy, PowerSnapshot)` é o ponto único de decisão sobre energia, usado pela manutenção e (quando *Respeitar as condições de energia da política 04…* está marcado) pela autoatualização.

| Entrada | Padrão (2.1) | Efeito |
|---|---|---|
| `RequireAcPower` | `0` | Quando `1`, aguarda até que o carregador esteja conectado. |
| `MinBatteryPercent` | `20` | Na bateria, aguarda enquanto a carga for menor que o valor. `0` = sem mínimo. |
| `PauseOnBatterySaver` | `0` | Quando `1`, aguarda enquanto a Economia de bateria / Economia de energia estiver ativa (`SYSTEM_POWER_STATUS.SystemStatusFlag`). |

Dispositivos sem bateria sempre passam. A barreira retorna **textos de motivo estáveis** (sem o percentual de bateria atual dentro do motivo), de modo que um adiamento é registrado uma vez e não a cada mudança na carga; o detalhe com o percentual atual vai apenas para a linha do log CMTrace. Um evento de mudança no status de energia desperta o worker imediatamente quando o dispositivo é conectado à tomada.

> **Mudança de comportamento 2.0 → 2.1:** na 2.0, `RequireAcPower` tinha como padrão `1` mesmo quando a política de *Salvaguardas* não estava configurada, de modo que notebooks nunca executavam na bateria. A 2.1 corrige o padrão.

Outras salvaguardas (inalteradas): espaço livre mínimo, tratamento de reinicialização pendente (a limpeza é executada; DISM/SFC aguardam a reinicialização), redes tarifadas (o DISM recorre ao `ScanHealth`, a menos que uma `/Source` local esteja definida), prioridade de CPU (`BelowNormal`) e um tempo limite global.

A detecção de rede tarifada (2.1) chama `INetworkCostManager::GetCost` (o sinal usado pelo Windows Update). Uma conexão é considerada tarifada quando o custo é *Fixed*, *Variable*, *Over data limit* ou *Roaming*; se a chamada COM falhar, é usada a verificação anterior de adaptadores WWAN.

---

## Máquina de estados de checkpoints

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Deferred: PowerGate / janela / disco / reinicialização pendente
    Deferred --> Idle: condição liberada (evento de energia, timer)
    Idle --> Running: ocorrência vencida (Scheduled / CatchUp / OnDemand)
    Running --> Running: etapa concluída → CompletedSteps + Flush()
    Running --> Interrupted: OnShutdown / queda de energia (evento 1011)
    Interrupted --> Running: próximo boot, mesma ocorrência, ResumeAttempts < Max
    Interrupted --> Failed: ResumeAttempts esgotado (evento 1002)
    Running --> Completed: todas as etapas concluídas (1000 / 1001 / 1002)
    Completed --> Idle: LastCoveredOccurrenceUtc avançou
```

1. **Reação instantânea a eventos do SO**: `RegNotifyChangeKeyValue` na chave de política (< 1 s), `OnPowerEvent` (retomada de suspensão/hibernação/Inicialização Rápida, tomada conectada) e `OnShutdown` (encerra a árvore de processos filhos, grava `Interrupted`, evento `1011`).
2. **Retomada por etapa**: em um ciclo típico (`Cleanmgr` → `ProfileCleanup` → `DISM_RestoreHealth` → `SFC_Pass1`), cada etapa concluída é gravada em `CompletedSteps` com `RegistryKey.Flush()`. Após uma reinicialização durante o `SFC_Pass1`, o próximo boot (novo `BootId`) incrementa `ResumeAttempts` e executa **somente** o `SFC_Pass1`.
3. **Cobertura monotônica**: `LastCoveredOccurrenceUtc` nunca retrocede; nenhuma janela é executada duas vezes.

---

## Pipeline de autoatualização (2.1)

### Integração com o loop do worker

A cada tick, o serviço:

1. **Consulta** uma instalação em andamento (`InProgressVersion`): verifica o processo/código de saída do `msiexec`, trata o `1618` (nova tentativa em 30 min), falhas e um watchdog de 45 minutos.
2. Se não houver instalação em andamento, avalia a **manutenção** como antes.
3. Avalia a **autoatualização** com `maintenanceBusy` = "o mutex global de manutenção está retido", de modo que uma atualização nunca começa durante um ciclo (e nunca interrompe o serviço no meio de um DISM).

Na inicialização, `ReconcileAfterStart()` compara a versão em execução com `InProgressVersion`: igual ou mais recente → sucesso (evento `1031`, downloads excluídos); caso contrário, o log do msiexec é analisado e a tentativa é registrada como falha (evento `1033`).

### Decisão (`Evaluate`)

```mermaid
flowchart TD
    A[tick] --> B{SelfUpdate Enabled?}
    B -- não --> Z[ocioso]
    B -- sim --> C{solicitação manual<br/>update --now?}
    C -- sim --> R[Executar]
    C -- não --> D{fingerprint do agendamento<br/>mudou?}
    D -- sim --> E[linha de base: cobrir a última ocorrência] --> Z
    D -- não --> F{ocorrência + jitter vencida<br/>e não coberta?}
    F -- não --> Z
    F -- sim --> G{RetryAfter já passou?}
    G -- não --> Z
    G -- sim --> H{no horário, ≤ 60 min,<br/>ou CatchUpIfMissed?}
    H -- não --> E2[cobrir e ignorar] --> Z
    H -- sim --> I{manutenção em execução?}
    I -- sim --> Z
    I -- não --> J{RespectSafeguards →<br/>PowerGate OK?}
    J -- não --> K[DeferredReason] --> Z
    J -- sim --> L{rede tarifada e<br/>DeferOnMeteredNetwork?}
    L -- sim --> K
    L -- não --> R
```

A **primeira** verificação agendada após habilitar a política aguarda a próxima ocorrência (a atual é usada como linha de base). Use `WinAutoRepair.exe update --now` para verificar imediatamente.

### Execução

| Etapa | Detalhe |
|---|---|
| Resolver | **GitHub**: `https://github.com/<repo>/releases/latest/download/WinAutoRepair-update.json` (ou `download/v<pin>/…` quando a versão está fixada), que não consome a cota anônima da API (60 requisições/hora por IP); fallback para `api.github.com` (`latest`, tag ou lista de releases para o canal de pré-lançamentos) com `SHA256SUMS.txt`. **HTTPS**: manifesto JSON (`version`, `url` — absoluta ou relativa — `sha256`) ou um `.msi` direto com `SHA256SUMS.txt`/`.sha256` ao lado. **Compartilhamento de arquivos**: `\\server\share\` ou pasta contendo `WinAutoRepair.msi` (+ checksum). |
| Aceitar | A versão candidata deve ser mais recente que a instalada ou igual à versão fixada. Uma versão que falhou duas vezes (`FailedVersion`/`FailedCount`) é ignorada até que exista uma mais recente (o `update --now` manual sobrepõe essa regra). |
| Baixar | Para `%ProgramData%\WinAutoRepair\Updates` (DACL protegida: somente SYSTEM e Administradores, proprietário Administradores). Somente HTTPS, inclusive após redirecionamentos; limite de 100 MB; proxy da política ou da máquina. |
| Verificar | SHA-256 conforme a política, o manifesto ou o arquivo de checksum, e/ou Authenticode (`WinVerifyTrust`, sem UI e sem consulta de revogação pela rede). *Exigir assinatura Authenticode válida* exige uma assinatura válida; *Thumbprint do certificado do assinante* fixa o certificado. **Sem evidência = rejeitado.** Em seguida, a tabela `Property` do MSI é lida com `msi.dll`: o `UpgradeCode` deve ser igual ao do produto e o `ProductVersion` deve ser igual à versão anunciada. |
| Instalar | O modo `NotifyOnly` termina aqui (evento `1030`). Caso contrário, `InProgressVersion` é gravado, o evento `1032` é registrado e `msiexec /i "<msi>" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable /l*v "<IME>\WinAutoRepair-SelfUpdate-msiexec.log"` é iniciado de forma desanexada. O Windows Installer para o serviço, executa o MajorUpgrade e inicia a nova versão, que faz a reconciliação. |
| Erros | Falhas de integridade/segurança → evento `1034`, ocorrência coberta (sem tempestade de novas tentativas). Erros transitórios (rede, 5xx) → nova tentativa após 60 min, até 2 vezes, depois evento `1033`. |

### Estado da autoatualização (`HKLM\SOFTWARE\WinAutoRepair`)

`SelfUpdateScheduleFingerprint`, `SelfUpdateLastCoveredUtc`, `SelfUpdateLastCheckUtc`, `SelfUpdateLastResult`, `SelfUpdateLastDetail`, `SelfUpdateAvailableVersion`, `SelfUpdateInProgressVersion`, `SelfUpdateInProgressSinceUtc`, `SelfUpdateFromVersion`, `SelfUpdateFailedVersion`, `SelfUpdateFailedCount`, `SelfUpdateRetryAfterUtc`, `SelfUpdateRetryCount`, `SelfUpdateDeferredReason`, `SelfUpdateManualRequest`. Eles são exibidos por `WinAutoRepair.exe status` e `status --json`.

### Modelo de confiança

- O serviço é executado como SYSTEM, portanto a origem da atualização é uma **fronteira de execução de código**. Somente origens HTTPS e SMB são aceitas, e todo pacote deve trazer evidência de integridade.
- Para a garantia mais forte, assine o seu MSI e defina **Exigir assinatura Authenticode válida** + **Thumbprint do certificado do assinante**; ou fixe o **SHA-256 esperado do MSI** junto com **Fixar versão** em cada anel (ring).
- Compartilhamentos de arquivos devem permitir gravação somente a administradores; as contas de computador (`Domain Computers`) precisam de acesso de leitura.
- Consulte o [SECURITY.md](../SECURITY.md#português) para a política de reporte e a lista de verificação de hardening.

---

## IDs de evento

| ID | Nível | Significado |
|---|---|---|
| 1000 / 1001 / 1002 | Informação / Aviso / Erro | Ciclo concluído com sucesso / com avisos / com falha |
| 1003 | Aviso | Ciclo adiado (motivo na mensagem) |
| 1010 | Informação | Ciclo iniciado |
| 1011 | Aviso | Ciclo interrompido, checkpoint salvo |
| 1020 | Informação | Serviço iniciado |
| 1021 | Informação | Agente desinstalado |
| 1030 | Informação | Atualização disponível (modo somente verificação/notificação) |
| 1031 | Informação | Agente atualizado (registrado pela nova versão) |
| 1032 | Informação | Instalando atualização |
| 1033 | Aviso / Erro | Falha na atualização (download, instalação ou novas tentativas esgotadas) |
| 1034 | Erro | Pacote de atualização rejeitado (integridade, assinatura, UpgradeCode ou versão) |
