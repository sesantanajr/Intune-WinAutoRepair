# Arquitetura técnica: Intune-WinAutoRepair 3.0

[English](ARCHITECTURE.md) · **Português (Brasil)**

O WinAutoRepair 3.0 é um serviço nativo do Windows (`WinAutoRepair.exe`, .NET Framework 4.8, x64) empacotado em um MSI. Ele roda como `NT AUTHORITY\SYSTEM`, lê a configuração de oito políticas baseadas em ADMX e, na agenda definida, libera espaço em disco em todos os perfis de usuário e depois repara o repositório de componentes e os arquivos do sistema com DISM e SFC. Esta página descreve o funcionamento interno. Para as configurações em si veja a [referência de políticas](POLICIES.pt-BR.md); para o modelo de ameaças veja o [SECURITY.md](../SECURITY.md#português).

**Conteúdo:** [Decisões de projeto](#decisões-de-projeto) · [Componentes](#componentes) · [Mapa do código](#mapa-do-código) · [Instalador](#instalador) · [Estrutura do registro](#estrutura-do-registro) · [Laço do serviço e prioridade do plano](#laço-do-serviço-e-prioridade-do-plano) · [Modelo de agendamento](#modelo-de-agendamento) · [Ciclo de manutenção](#ciclo-de-manutenção) · [Motor de limpeza](#motor-de-limpeza) · [Fluxo de reparo](#fluxo-de-reparo) · [Retomada e checkpoints](#retomada-e-checkpoints) · [Controle de processos](#controle-de-processos-job-object) · [Condições de energia e rede](#condições-de-energia-e-rede) · [Autoatualização](#autoatualização) · [Proteção contra desinstalação](#proteção-contra-desinstalação) · [Linha de comando](#linha-de-comando) · [Logs, resumo e eventos](#logs-resumo-e-eventos) · [Constantes do motor](#constantes-do-motor)

## Decisões de projeto

| Decisão | Motivo |
|---|---|
| Somente Windows 11 24H2 (build 26100) ou posterior, 64 bits | Uma plataforma suportada significa um comportamento testado: a condição de inicialização do MSI recusa builds anteriores e o CI prova isso na build 26100 e na build 20348 (a instalação falha). |
| MSI mais serviço do Windows | Intune e Group Policy implantam MSI nativamente, o serviço inicia no boot sem usuário e a conta `LocalSystem` pode limpar todos os perfis e executar DISM e SFC. |
| Políticas ADMX, sem configuração por JSON ou script | A configuração é uma política padrão do Windows (`HKLM\SOFTWARE\Policies`), entregue pelo Policy CSP do Intune ou pelo Group Policy e lida em tempo real. |
| Oito políticas, ADML somente em inglês | Tudo que não vale um ajuste é um padrão fixo do motor ([constantes](#constantes-do-motor)). O Intune só importa modelos en-US de qualquer forma. |
| .NET Framework 4.8 (`net48`), sem dependências externas | Presente em todo Windows 11. Até o leitor e o gravador de JSON são próprios (`MiniJson`, `SimpleJson`). |
| Limpador nativo em vez de só `cleanmgr` | O `cleanmgr` executado como SYSTEM só enxerga o perfil do SYSTEM. O agente percorre os perfis por conta própria e ainda aciona os manipuladores do Disk Cleanup, mas só dentro do serviço SYSTEM: fora dele o `cleanmgr` pode esperar para sempre por uma janela oculta, então uma execução no console ignora essa etapa. |
| O agente nunca reinicia o dispositivo | Um reinício pendente adia o reparo e gera o evento 1004; reiniciar é decisão do usuário ou da ferramenta de gerenciamento. |

## Componentes

```mermaid
flowchart TB
  subgraph Mgmt["Plano de gerenciamento"]
    INT["Intune: Imported<br/>Administrative templates"]
    GPO["Group Policy do<br/>Active Directory"]
  end
  subgraph Dev["Dispositivo com Windows 11 24H2+"]
    REG[("HKLM\SOFTWARE\Policies\<br/>WinAutoRepair<br/>8 políticas")]
    SVC["Serviço WinAutoRepair<br/>LocalSystem, início automático atrasado"]
    ORC["MaintenanceOrchestrator<br/>plano, ciclo, checkpoints"]
    CLN["DiskCleaner<br/>todos os perfis"]
    TOOLS["ProcessRunner + Job Object<br/>DISM, SFC, cleanmgr"]
    SU["SelfUpdate<br/>consulta, verifica, msiexec"]
    UP["UninstallProtection<br/>CA_UninstallCheck"]
    ST[("HKLM\SOFTWARE\WinAutoRepair<br/>estado")]
    LOGS["Pasta de logs do IME<br/>CMTrace, DISM, SFC, JSON"]
    EVT["Log de Eventos Application<br/>origem WinAutoRepair"]
    CLI["WinAutoRepair.exe<br/>status, policy, run, trigger, update"]
  end
  INT --> REG
  GPO --> REG
  REG -->|"notificação de mudança<br/>e ciclo de 30 s"| SVC
  SVC --> ORC
  SVC --> SU
  SVC -->|"protege a chave"| REG
  ORC --> CLN
  ORC --> TOOLS
  ORC <--> ST
  SU <--> ST
  ORC --> LOGS
  ORC --> EVT
  CLI -->|"comandos personalizados do SCM<br/>128, 129, 130"| SVC
  CLI --> REG
  UP -.->|"ação personalizada adiada<br/>durante a remoção do MSI"| REG
```

| Componente | Função |
|---|---|
| **Serviço do Windows** `WinAutoRepair` | `LocalSystem`, início automático atrasado, recuperação do Service Control Manager (reinício após 60 s). É dono do laço, do mutex de manutenção e do tempo de vida de todo processo filho. |
| **`MaintenanceOrchestrator`** | Transforma a política efetiva e o estado em um plano, executa o ciclo etapa por etapa e grava checkpoints. |
| **`DiskCleaner`** | O motor nativo de limpeza multiperfil, com suporte a simulação (auditoria). |
| **`ProcessRunner`** | Inicia DISM, SFC e `cleanmgr` ocultos, captura a saída, aplica limites de tempo e encerra a árvore de processos por meio de um Job Object. |
| **`SelfUpdate`** | Consulta a origem da atualização, verifica o pacote, executa o `msiexec` e confirma o resultado após o reinício do serviço. |
| **`UninstallProtection`** | A verificação de senha executada pelo MSI e a proteção da chave de política. |
| **CLI** (o mesmo `WinAutoRepair.exe`) | `status`, `policy`, `trigger`, `run`, `update`, `version`. Conversa com o serviço por comandos personalizados do SCM, nunca por porta de rede. |
| **Scripts do Intune** | Scripts de detecção e desinstalação do app Win32, Remediations (verificação de saúde e reparo) e descoberta de Custom compliance. Opcionais, fora do agente. |

## Mapa do código

```
src/
  WinAutoRepair.Core/   Biblioteca do motor (alvo net48 para o agente, mais net8.0, ou net10.0 fora do Windows, para os testes)
    Constants.cs            WarConstants (nomes, caminhos, origem de eventos, comandos do SCM) e EngineDefaults
    PolicyModel.cs          Esquema de políticas (fonte única do teste de paridade com o ADMX), limites de faixa, EffectivePolicy
    ScheduleCalculator.cs   Ocorrências, atraso aleatório determinístico, catch-up
    MaintenanceOrchestrator.cs  Avaliação do plano, ciclo, etapas, checkpoints, JSON de resumo
    DiskCleaner.cs          Limpeza nativa de perfis, pastas do sistema e Lixeira
    ToolRunners.cs          Execução de DISM, SFC e cleanmgr; classificadores de resultado do SFC e do DISM
    ProcessRunner.cs        Execução oculta de processos, decodificação de saída, Job Object, encerramento da árvore
    SystemInspector.cs      Energia, rede limitada, reinício pendente, espaço livre, id do boot; PowerGate; caminhos do sistema
    StateStore.cs           Estado no registro (RegistryStateStore) e um equivalente em memória para testes
    SelfUpdate.cs           Máquina de estados da autoatualização e planejador de atualização
    SelfUpdatePlatform.cs   Transporte HTTPS, verificador de pacote (SHA-256, Authenticode, identidade do MSI), instalador
    UninstallProtection.cs  Verificação de senha, comparação em tempo constante, proteção da chave de política
    Logging.cs              Logger CMTrace com rotação, gravador do Log de Eventos
    MiniJson.cs, SimpleJson.cs  Leitor e gravador de JSON sem dependências
  WinAutoRepair.Agent/  Executável
    Program.cs              Ponto de entrada da CLI e comandos internos (service, uninstall-check, cleanup-uninstall)
    WinAutoRepairService.cs Laço do serviço, monitor do registro, eventos de energia, comandos personalizados do SCM
installer/
  Package.wxs               MSI do WiX v5: serviço, ADMX/ADML, condições de inicialização, ações personalizadas
ADMX/                       WinAutoRepair.admx e en-US/WinAutoRepair.adml
Intune/                     Detecção e desinstalação Win32, Remediations, Custom compliance
tools/                      Build-Release.ps1, New-PolicyReference.py, ferramentas de capturas de tela
tests/                      Testes unitários xUnit (26) e a suíte Pester de ponta a ponta (executada como SYSTEM no CI)
```

Todo efeito externo (registro, execução de processos, status de energia, HTTP, Log de Eventos) fica atrás de uma interface (`IStateStore`, `IToolExecutor`, `ISystemInspector`, `IWarLogger`, `IUpdateTransport`, `IUpdatePackageVerifier`, `IUpdateInstaller`). Por isso o planejador, a agenda, a máquina de estados da autoatualização e o esquema de políticas têm testes unitários sem precisar de um serviço do Windows.

## Instalador

`installer/Package.wxs` (WiX Toolset v5) gera o `WinAutoRepair.msi`:

| Aspecto | Comportamento |
|---|---|
| Identidade | `UpgradeCode` fixo `7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201`. O ProductCode muda a cada versão (MajorUpgrade), então a detecção deve usar a versão do arquivo ou o `UpgradeCode`, nunca o código do produto. |
| Condições de inicialização | Windows de 64 bits com build 26100 ou posterior e .NET Framework 4.8 ou posterior (release 528040). Ignoradas quando o produto já está instalado, para que a remoção nunca falhe por causa delas. |
| Serviço | `WinAutoRepair` em `C:\Program Files\WinAutoRepair`, `LocalSystem`, início automático atrasado, recuperação: reinício após 60 s. |
| Modelos | `ADMX\WinAutoRepair.admx` e `ADMX\en-US\WinAutoRepair.adml` são copiados para `C:\Program Files\WinAutoRepair\PolicyDefinitions`. Com `INSTALL_LOCAL_ADMX=1` também vão para `C:\Windows\PolicyDefinitions` (a escolha fica em `HKLM\SOFTWARE\WinAutoRepair\InstallLocalAdmx`, então as atualizações a mantêm). |
| Atualizações | Rebaixamento é bloqueado e a mesma versão não é reinstalada. O serviço é parado para a troca e iniciado de novo. |
| Desinstalação | `UNINSTALL_PASSWORD` (propriedade segura e oculta) alimenta a verificação da proteção; `CA_CleanupOnUninstall` remove os flags de limpeza `StateFlags4242`, a chave de estado e `%ProgramData%\WinAutoRepair`. A pasta de logs do Intune é mantida. `ARPNOMODIFY=1` esconde o botão Modificar. |

## Estrutura do registro

**Política** (somente leitura para o agente, gravada pelo Intune ou pelo Group Policy), `HKLM\SOFTWARE\Policies\WinAutoRepair`:

| Chave | Política | Valores (principais) |
|---|---|---|
| raiz | 1. Enable automatic maintenance | `Enabled`, `OperationMode`, `VerboseLogging` |
| `Schedule` | 2. Maintenance schedule | `Configured`, `Frequency`, `Hour`, `Minute`, `Sunday`..`Saturday`, `DayOfMonth`, `MonthlyWeekOrdinal`, `IntervalHours`, `RandomJitterMinutes`, `CatchUpIfMissed` |
| `OnDemand` | 3. Run maintenance now | `Enabled`, `RunToken`, `Scope`, `BypassSafeguards` |
| `Safeguards` | 4. Power and network conditions | `Configured`, `RequireAcPower`, `MinBatteryPercent`, `PauseOnBatterySaver`, `SkipDismOnMeteredNetwork` |
| `Repair` | 5. System repair | `Configured`, `RepairSource`, `LimitAccess` |
| `Cleanup` | 6. Disk cleanup | `Configured`, as chaves de cada grupo, `RecycleBinMinAgeDays`, `MinFileAgeDays` |
| `SelfUpdate` | 7. Agent self-update | `Enabled`, `Source`, `TargetVersion`, `SignerThumbprint`, mais os valores da própria agenda na mesma chave |
| `UninstallProtection` | 8. Uninstall protection | `Enabled`, `Password` (texto simples ou `sha256:<hex>`) |

Todos os inteiros são validados por faixa em um único esquema: valores fora da faixa são ajustados ao limite, valores malformados ou ausentes voltam ao padrão. *Disabled* e *Not configured* se comportam do mesmo jeito em todas as políticas: valem os padrões internos, o que nas políticas 1, 3, 7 e 8 significa recurso desligado.

**Estado** (gravado pelo serviço), `HKLM\SOFTWARE\WinAutoRepair`:

| Grupo | Valores |
|---|---|
| Ciclo | `RunState` (`Running`, `Interrupted`, ...), `CompletedSteps`, `CurrentStep`, `ResumeAttempts`, `ActiveStartedUtc`, `ActiveBootId`, `ActiveMode`, `ActiveBypassSafeguards`, `ActiveOccurrenceUtc`, `ActiveReason` |
| Último resultado | `LastRun*`, `LastSuccessUtc`, `LastCoveredOccurrenceUtc`, `LastProcessedToken`, `PendingServiceTrigger` |
| Adiamento | `DeferredRepairSinceUtc`, `DeferredOccurrenceUtc`, `LastWinSxSCleanupUtc` |
| Detecção de mudanças | `ScheduleFingerprint`, `PolicyFingerprint` |
| Autoatualização | `SelfUpdate*` (última verificação, último resultado, contadores de nova tentativa, versão com falha, marcador de andamento) |
| Instalação | `InstalledByMsi`, `MsiVersion`, `InstallPath`, `InstallLocalAdmx` |

O id do boot usado para detectar um reinício vem de `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters\BootId`.

## Laço do serviço e prioridade do plano

```mermaid
flowchart TD
  W["Espera: ciclo de 30 s, mudança na chave de política<br/>(debounce de 400 ms), evento de energia, comando do SCM"] --> L["Carrega a política efetiva"]
  L --> LG["Configura o log"]
  LG --> H["Protege a chave de política<br/>se a proteção contra desinstalação estiver habilitada"]
  H --> P["SelfUpdate.Poll<br/>confirma uma atualização concluída"]
  P --> U{"Atualização em andamento?"}
  U -- sim --> E2["Avalia só a autoatualização<br/>(ignorada enquanto a manutenção segura o mutex)"]
  U -- não --> S["SyncPolicyAndEvaluate"]
  S --> X{"Plano?"}
  X -- nenhum --> W
  X -- sim --> C["ExecuteCycle<br/>(Global\WinAutoRepair.Execution)"]
  C --> W
  E2 --> W
```

O serviço acorda imediatamente com uma mudança na chave de política (`RegNotifyChangeKeyValue`, debounce de 400 ms, que absorve a rajada de valores gravada por uma sincronização MDM), com eventos de energia (retorno da suspensão, mudança do estado de energia) e com os comandos personalizados do SCM `128` (iniciar agora), `129` (recarregar política) e `130` (atualizar agora). Fora isso, executa a cada 30 segundos. Só um ciclo de manutenção roda por vez (`Global\WinAutoRepair.Execution`); o comando `run` da CLI usa o mesmo mutex.

O `SyncPolicyAndEvaluate` escolhe **um** plano, nesta ordem:

| Prioridade | Plano | Condição |
|---|---|---|
| 1 | **Retomar** um ciclo interrompido | `RunState` é `Running` ou `Interrupted` e o id do boot mudou (ou o serviço reiniciou): retoma se menos de 3 tentativas foram usadas, depois de 5 minutos de espera pós-boot, com o modo e o flag de bypass (`ActiveBypassSafeguards`) com que começou. Caso contrário o ciclo é marcado como falho (evento 1002). |
| 2 | **Reparo adiado** | Um reparo foi adiado por reinício pendente e o dispositivo reiniciou: executa um ciclo só de reparo. |
| 3 | **Sob demanda** | O `RunToken` da política 3 difere de `LastProcessedToken`. Funciona mesmo com a manutenção agendada desligada. Roda com o flag *Ignore power and network conditions* da política. |
| 4 | **Gatilho do serviço** | `WinAutoRepair.exe trigger` (comando 128 do SCM) definiu `PendingServiceTrigger`. Usa o Operation mode efetivo, funciona mesmo com a manutenção agendada desligada e respeita as condições de energia e rede. |
| 5 | **Agenda** | Exige a política 1 habilitada: há uma ocorrência devida, ou perdida e com catch-up aplicável. |

## Modelo de agendamento

O `ScheduleCalculator` é uma função pura sobre a política de agenda e o relógio local, por isso tem cobertura completa de testes unitários.

| Frequência | Ocorrência |
|---|---|
| Daily | Todo dia em `Hour:Minute` |
| Weekly | O dia da semana escolhido em `Hour:Minute` (padrão: quarta-feira 02:00) |
| Biweekly | A cada duas semanas no dia da semana escolhido. As semanas são contadas a partir da segunda-feira de 2024-01-01, então todos os dispositivos concordam sobre quais semanas estão ativas |
| Monthly on a day | `DayOfMonth`, ou o último dia nos meses mais curtos (`min(dia, dias do mês)`) |
| Monthly on the Nth weekday | `MonthlyWeekOrdinal` de 1 a 4, ou `5` = último, para o dia da semana escolhido |
| Every N hours | `IntervalHours` (1 a 168), ancorado em 2024-01-01 `Hour:Minute` |

- **Atraso aleatório (jitter).** Um atraso de 0 até `RandomJitterMinutes` é somado a cada ocorrência. Ele vem de um SHA-256 do nome da máquina e da ocorrência, então cada dispositivo tem um deslocamento estável e diferente, e a frota não atinge a rede e os servidores no mesmo minuto.
- **Tolerância de pontualidade.** Uma ocorrência está "no horário" por 20 minutos após o início com o atraso; depois disso é considerada perdida.
- **Catch-up.** Se uma ocorrência foi perdida porque o dispositivo estava desligado ou suspenso e o catch-up está ligado, o ciclo roda uma vez depois de 5 minutos de espera pós-boot, desde que a ocorrência perdida tenha no máximo 30 dias. `LastCoveredOccurrenceUtc` registra a ocorrência atendida para que nunca rode duas vezes.
- **Impressão digital.** `ScheduleFingerprint` é um hash da política de agenda. Quando muda, o agente reposiciona a linha de base na nova agenda e não executa retroativamente a anterior.

## Ciclo de manutenção

```mermaid
flowchart TD
  A["Plano escolhido"] --> PG{"Condições de energia<br/>e rede OK?<br/>(ou ignoradas)"}
  PG -- não --> DEF["Espera: evento 1003<br/>(uma vez por motivo)"]
  PG -- sim --> S0["Evento 1010: ciclo iniciado<br/>RunState = Running"]
  S0 --> M{"O modo inclui<br/>limpeza?"}
  M -- sim --> C1["Etapa: Cleanup<br/>limpador nativo, depois cleanmgr<br/>(cleanmgr: só no serviço SYSTEM,<br/>Audit: só estimativa)"]
  M -- não --> R
  C1 --> R{"O modo inclui<br/>reparo?"}
  R -- sim --> R1["Etapa: Repair<br/>veja Fluxo de reparo"]
  R -- não --> Z
  R1 --> Z{"Modo com limpeza e<br/>limpeza de componentes devida?"}
  Z -- sim --> CC["Etapa: ComponentCleanup<br/>DISM /StartComponentCleanup"]
  Z -- não --> FIN
  CC --> FIN["Resultado: Success, Warning ou Failed<br/>eventos 1000, 1001, 1002; 1004 se precisar reiniciar<br/>grava o Summary.json"]
```

**Modos de operação** (política 1 e o escopo de uma execução sob demanda): 1 *Full* (limpeza e depois reparo), 2 *Repair only*, 3 *Cleanup only*, 4 *Audit only*.

| Etapa | Nome nos logs e no estado | O que executa |
|---|---|---|
| 1 | `FileCleanup`, depois `Cleanmgr` | O limpador nativo e depois `cleanmgr /sagerun:4242` apenas com os manipuladores dos grupos habilitados. `Cleanmgr` é reportado como *Skipped* quando o ciclo não roda dentro do serviço SYSTEM (um `run` no console). Em *Audit only*: `FileCleanup_Estimate`, uma simulação que não apaga nada. |
| 2 | `DISM_RestoreHealth`, `SFC_Pass1`, `SFC_Pass2`, ou `RepairDeferred` / `DiskSpaceCheck` | Veja o [Fluxo de reparo](#fluxo-de-reparo). Em *Audit only*: `DISM_ScanHealth` e `SFC_VerifyOnly`. |
| 3 | `ComponentCleanup` | `DISM /Online /Cleanup-Image /StartComponentCleanup` (mais `/ResetBase` se habilitado). Só quando o ciclo não é de auditoria, o modo inclui limpeza, o grupo *Windows Update files* ou *Reset base* está ligado, passaram pelo menos 7 dias desde a última execução e não há reinício pendente. |

Limites: um ciclo não pode passar de 480 minutos. Tempos máximos: DISM 150 min, SFC 120 min, `cleanmgr` 60 min, limpeza de componentes 120 min. O resultado é **Success** quando todas as etapas tiveram sucesso, **Warning** quando uma etapa terminou com aviso ou foi adiada (por exemplo, um reparo adiado por reinício pendente, uma verificação em rede limitada que encontrou corrupção reparável ou uma primeira passada do SFC que precisou da segunda) e **Failed** quando alguma etapa falhou. Um reinício de que o reparo precise é informado à parte, com o evento 1004. O dispositivo nunca é reiniciado.

## Motor de limpeza

O `DiskCleaner` roda no serviço como SYSTEM. Ele enumera os diretórios de perfil a partir de `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList` (SIDs `S-1-5-21-*` para contas locais e de domínio, `S-1-12-1-*` para contas Entra ID), então alcança perfis de usuários que não estão conectados.

| Grupo | Alvos |
|---|---|
| **Temporary files** | `Windows\Temp`, `Windows\SystemTemp`, as pastas temporárias das contas `systemprofile`, `LocalService` e `NetworkService` e `AppData\Local\Temp` de cada perfil |
| **Browser caches** | `User Data` do Edge, Chrome e Brave (`Cache`, `Code Cache`, `GPUCache`, `DawnCache`, `DawnWebGPUCache`, `DawnGraphiteCache` em cada perfil, mais `ShaderCache`, `GrShaderCache`, `GraphiteDawnCache` na raiz), o cache WebView2 do novo Teams, o `cache2` do Firefox e o `INetCache`. Nunca cookies, senhas, favoritos, histórico ou extensões |
| **Windows Update files** | `SoftwareDistribution\Download` (idade mínima de 3 dias, mesmo que a idade mínima de arquivo seja menor), apenas quando a pilha de manutenção está ociosa (sem `Microsoft.Update.Installer` ocupado, sem `TiWorker`) e sem reinício pendente. Também habilita a etapa de limpeza do repositório de componentes; seus manipuladores do `cleanmgr` são Delivery Optimization e BranchCache |
| **Error reports and logs** | Filas do WER em `ProgramData` e por perfil, `CrashDumps`, `Minidump`, `LiveKernelReports` (`*.dmp`), `MEMORY.DMP` e logs `CbsPersist_*` com mais de 7 dias |
| **System caches** | `thumbcache_*` e `iconcache_*` (sempre limpos, idade 0), cache de shaders do DirectX (`D3DSCache`), caches de shaders de NVIDIA, AMD e Intel |
| **Recycle Bin** | Cada unidade fixa, cada pasta de SID; um item é removido quando o `LastWriteTime` do metadado `$I` (o momento da exclusão) é mais antigo que `RecycleBinMinAgeDays` (0 = tudo); `$R` e `$I` são removidos juntos |
| Previous Windows installation, Old driver packages, Reset base | Desligados por padrão. Os dois primeiros não têm alvo nativo: são executados só pelos seus manipuladores do `cleanmgr`, então só rodam no serviço SYSTEM. Reset base acrescenta `/ResetBase` à limpeza do repositório de componentes |

Regras de segurança, aplicadas no código e cobertas pelos testes de ponta a ponta:

- **Nunca segue pontos de reanálise.** Junctions e links simbólicos de diretório não são percorridos; para um link simbólico de arquivo só o link é apagado, nunca o destino.
- **Filtro de idade.** Um arquivo só é apagado quando o mais novo entre a data de criação e a de última gravação é mais antigo que o corte (`MinFileAgeDays`, padrão 2).
- Arquivos em uso e arquivos com acesso negado são ignorados sem fazer o ciclo falhar. Diretórios que ficam vazios são removidos, mas nunca a própria raiz do alvo.
- **Simulação.** Em *Audit only* o mesmo percurso roda e apenas conta bytes e arquivos.
- **`cleanmgr` só no serviço SYSTEM.** O `cleanmgr` foi feito para um usuário interativo e, iniciado de um console de administrador, esperou para sempre por uma janela oculta no CI. Por isso a etapa verifica a identidade do processo: fora do SYSTEM ela é ignorada com a mensagem *Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger')*, e o limpador nativo e a limpeza do repositório de componentes continuam rodando. No serviço, `StateFlags4242` é definido como 2 só para os manipuladores dos grupos habilitados e limpo em todos os outros; então `cleanmgr /sagerun:4242` roda com limite de 60 minutos. Os flags são limpos de novo na desinstalação do produto.

## Fluxo de reparo

```mermaid
flowchart TD
  A["Etapa de reparo"] --> AU{"Audit only?"}
  AU -- sim --> AUD["DISM /ScanHealth<br/>SFC /verifyonly"]
  AU -- não --> PR{"Reinício pendente?<br/>(CBS RebootPending ou<br/>WindowsUpdate RebootRequired)"}
  PR -- sim --> D["Adia: etapa RepairDeferred<br/>evento 1003, roda após o próximo boot"]
  PR -- não --> FS{"A unidade do sistema tem<br/>1024 MB livres?"}
  FS -- não --> F["DiskSpaceCheck falhou"]
  FS -- sim --> MT{"Rede limitada,<br/>sem origem local,<br/>SkipDismOnMeteredNetwork?"}
  MT -- sim --> SC["Somente DISM /ScanHealth"]
  MT -- não --> RH["DISM /RestoreHealth<br/>(/Source e /LimitAccess se definidos)"]
  RH --> S1["SFC /scannow, passada 1"]
  SC --> S1
  S1 --> Q{"A passada 1 reparou arquivos<br/>ou deixou algum sem reparo?"}
  Q -- sim --> S2["SFC passada 2"]
  Q -- não --> OUT
  S2 --> OUT["Classifica o resultado"]
```

- O DISM sempre roda com `/English /LogPath <logs>\WinAutoRepair-DISM.log /LogLevel:3`, mais `/NoRestart` no `/RestoreHealth` e na limpeza do repositório de componentes. A origem de reparo (`/Source`) e `/LimitAccess` são acrescentados somente ao `/RestoreHealth`; o `/ScanHealth` (Audit only, redes limitadas) nunca os usa.
- O resultado do `SFC` é lido principalmente das linhas `[SR]`, independentes de idioma, que ele grava no `CBS.log` (copiadas para `WinAutoRepair-SFC.log`); o texto localizado do console é só alternativa. Classes: sem violações, reparado, sem reparo, corrupção encontrada (somente verificação), reinício pendente, falha.
- A segunda passada do SFC só roda quando a primeira reparou algo ou não conseguiu reparar tudo, para provar que os reparos se mantiveram.
- O agente nunca reinicia o dispositivo. Se o reparo deixar um reinício pendente, o evento **1004** é gravado junto com o resultado do ciclo.

## Retomada e checkpoints

Um ciclo é uma lista de etapas. Depois de cada etapa o orquestrador a registra em `CompletedSteps` e mantém `CurrentStep` e `RunState` no registro, junto com o modo, a ocorrência e o motivo que iniciaram o ciclo e o id do boot (`ActiveBootId`).

| Evento | O que acontece |
|---|---|
| Parada do serviço, desligamento ou reinício durante uma etapa | O cancelamento encerra a árvore de processos filhos, `RunState` vira `Interrupted`, a etapa não é marcada como concluída e o evento **1011** é gravado. |
| Próxima inicialização | `ResumeAttempts` aumenta e o ciclo retoma **da etapa inacabada**, pulando as concluídas, depois de 5 minutos de espera pós-boot. O ciclo mantém o modo e o flag de bypass: uma execução sob demanda iniciada com *Ignore power and network conditions* é retomada com o mesmo bypass (`ActiveBypassSafeguards`), enquanto uma execução agendada é retomada sob as condições normais. |
| Terceira tentativa com falha | O ciclo é marcado como falho (evento 1002) para que um ciclo com defeito não entre em laço. |
| Queda de energia | Nenhum cancelamento roda, mas os checkpoints já gravados sobrevivem; o id do boot é diferente, então vale a mesma lógica de retomada. |

A suíte de ponta a ponta prova isso: para o serviço no meio de uma execução real do DISM, confere que a árvore de processos desapareceu, reinicia o serviço e verifica que o ciclo termina e que o SFC restaurou um arquivo deliberadamente corrompido.

## Controle de processos (Job Object)

O `ProcessRunner` inicia toda ferramenta externa oculta, com a entrada padrão fechada, e a associa a um **Job Object** do Windows configurado com `KILL_ON_JOB_CLOSE` e classe de prioridade abaixo do normal para toda a árvore (então o `DismHost.exe` e os demais filhos a herdam). A saída é capturada e decodificada (com tratamento de OEM e UTF-16). Quando um limite de tempo expira, o ciclo é cancelado ou o serviço para, a árvore é encerrada pelo job, com `taskkill /T /F` como alternativa. Se o próprio agente morrer, o fechamento do handle do job encerra as ferramentas, então nenhum DISM órfão fica segurando a pilha de manutenção.

## Condições de energia e rede

Avaliadas antes de um ciclo começar (e antes de uma autoatualização agendada instalar), a menos que a execução use *bypass* (política 3 *Ignore power and network conditions*, ou `run --force`).

| Regra (política 4) | Padrão | Efeito |
|---|---|---|
| Sem bateria, ou na tomada | n/a | Sempre permitido |
| `RequireAcPower` | desligado | Na bateria o ciclo espera |
| `MinBatteryPercent` | 20 | Na bateria abaixo dessa carga o ciclo espera (0 desativa) |
| `PauseOnBatterySaver` | desligado | Com a Economia de Bateria ligada, o ciclo espera |
| `SkipDismOnMeteredNetwork` | ligado | Em conexão limitada e sem origem local de reparo, o DISM só verifica (sem download) |

Uma conexão limitada é detectada pelo `INetworkCostManager` do Windows (fixa, variável, acima do limite de dados ou em roaming), com o estado da interface WWAN como alternativa. Uma espera é registrada e exibida como o evento **1003** uma vez por motivo, e o ciclo começa assim que a condição passa.

**O que o *bypass* ignora.** A verificação de energia acima, o adiamento do reparo por reinício pendente, a verificação de 1024 MB livres e a regra de somente verificar em redes limitadas. Ele é guardado no checkpoint do ciclo, então sobrevive a uma interrupção (veja [Retomada e checkpoints](#retomada-e-checkpoints)).

**Autoatualização e as condições.** Uma autoatualização agendada sempre espera uma rede sem limite de dados e respeita as regras de energia, qualquer que seja o estado das caixas da política 4 (essas duas condições são fixas na 3.0). `WinAutoRepair.exe update --now` é a exceção: ele ignora as duas e o estado *Enable* da política, e só espera enquanto um ciclo de manutenção segura o mutex.

## Autoatualização

```mermaid
flowchart TD
  T["Agenda própria ou<br/>update --now"] --> RS["Resolve a origem"]
  RS --> FM["Obtém o manifesto ou a release<br/>somente HTTPS, limite de 100 MB"]
  FM --> N{"Mais nova que a instalada,<br/>ou igual à fixada?"}
  N -- não --> IDLE["Nada a fazer"]
  N -- sim --> DL["Baixa para<br/>%ProgramData%\WinAutoRepair\Updates<br/>(só SYSTEM e Administrators)"]
  DL --> V["Verifica: SHA-256 e/ou Authenticode,<br/>impressão digital, ProductName, UpgradeCode, ProductVersion"]
  V -- rejeitado --> RJ["Evento 1034, apaga o pacote,<br/>sem nova tentativa até a próxima janela"]
  V -- ok --> GATE{"Manutenção ociosa,<br/>energia e rede OK?"}
  GATE -- não --> WAIT["Espera"]
  GATE -- sim --> IN["Evento 1032<br/>msiexec /i ... /qn /norestart<br/>REBOOT=ReallySuppress"]
  IN --> RC["O serviço reinicia na nova versão<br/>ReconcileAfterStart"]
  RC -- versão confere --> OK["Evento 1031"]
  RC -- não --> FL["Evento 1033, nova tentativa em 60 min,<br/>ignora a versão após 2 falhas"]
```

**Resolução da origem** (automática, não há opção de tipo de origem):

| Valor da origem | Resolvido como |
|---|---|
| Vazio | O repositório oficial `sesantanajr/Intune-WinAutoRepair` no GitHub |
| `owner/repo` ou uma URL `github.com` | GitHub Releases: o asset `WinAutoRepair-update.json` por `releases/latest/download` e, como alternativa, a API REST |
| `https://...json` | Um manifesto (versão, URL do MSI, SHA-256) |
| `https://...msi` | Um MSI direto, com `SHA256SUMS.txt` ou um arquivo `.sha256` ao lado |
| Caminho UNC, caminho local ou pasta | Um MSI com um arquivo de checksum ao lado |

**Verificação** (`WindowsPackageVerifier`), toda ela antes de o `msiexec` rodar:

1. **Evidência de integridade obrigatória.** O pacote precisa ter um SHA-256 da release, do manifesto ou do arquivo vizinho que confira, e/ou uma assinatura Authenticode válida. Sem nenhum dos dois é rejeitado por não ter evidência de integridade.
2. **Fixação do assinante.** Se `SignerThumbprint` estiver definido, uma assinatura válida é obrigatória e a impressão digital do certificado de assinatura precisa ser igual a ela. A validade da assinatura usa o `WinVerifyTrust` **sem verificação de revogação** (funciona offline); a cadeia ainda precisa ser confiável.
3. **Identidade do MSI.** O `ProductName` e o `UpgradeCode` do MSI precisam ser o do produto e a `ProductVersion` precisa ser igual à versão anunciada pela origem.
4. **Regra de versão.** A versão precisa ser mais nova que a instalada ou exatamente a versão fixada. Rebaixamento nunca é instalado, e o `MajorUpgrade` também o bloqueia.

**Instalação e confirmação.** O instalador executa `msiexec /i "<msi>" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable /l*v "<logs do IME>\WinAutoRepair-SelfUpdate-msiexec.log"` e grava um marcador de andamento. O MSI substitui o serviço, que inicia de novo como a nova versão; o `ReconcileAfterStart` compara a versão em execução com a de destino e grava o evento **1031** (sucesso) ou **1033** (falha). Um watchdog de 45 minutos dá como falha uma instalação que nunca responde. Windows Installer ocupado (1618) tenta de novo após 30 minutos; erros transitórios (rede, proxy, indisponibilidade) tentam de novo a cada 60 minutos, no máximo 3 tentativas. Uma versão que falhou duas vezes é ignorada até que uma mais nova seja publicada (um `update --now` manual ignora essa regra). Um pacote rejeitado (evento 1034) é apagado e não é tentado de novo até a próxima janela.

**Agenda e condições.** A autoatualização tem agenda própria, guardada na própria chave de política `SelfUpdate` (padrão: semanal, terça-feira às 12:00, com até 120 minutos de atraso aleatório). Uma ocorrência está no horário por 60 minutos; depois disso vira catch-up e espera o atraso pós-boot. Ela nunca inicia enquanto o mutex de manutenção está ocupado e respeita as [condições de energia e rede](#condições-de-energia-e-rede).

**Fixo na 3.0** (não são mais opções de política): modo (baixar e instalar; `update --check` apenas valida), somente versões estáveis, condições de energia e de rede limitada sempre respeitadas nas atualizações agendadas, proxy do sistema, sem campo de hash esperado (o hash vem da origem) e uma impressão digital de assinante fixada sempre torna a assinatura obrigatória. As versões oficiais não têm assinatura Authenticode (o workflow de release não tem etapa de assinatura); por isso, com a origem padrão, a evidência de integridade é o SHA-256 publicado na mesma versão; veja o [SECURITY.md](../SECURITY.md#integridade-da-autoatualização).

## Proteção contra desinstalação

```mermaid
sequenceDiagram
  participant A as Admin ou Intune
  participant M as Windows Installer
  participant CA as CA_UninstallCheck (SYSTEM)
  participant R as Chave de política
  A->>M: msiexec /x ... UNINSTALL_PASSWORD=...
  M->>CA: ação personalizada adiada após InstallInitialize
  CA->>R: lê UninstallProtection (Enabled, Password)
  alt Não habilitada ou sem senha
    CA-->>M: saída 0, continua
  else Senha correta (texto simples ou sha256:hex)
    CA-->>M: saída 0, evento 1023
  else Ausente ou errada
    CA-->>M: saída 1, evento 1022
    M-->>A: erro 1603 e reversão
  end
```

- **Onde roda.** `CA_UninstallCheck` é uma ação personalizada adiada, sem representação de usuário (SYSTEM), que executa `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` (`HideTarget`, para manter o valor fora do log do MSI). Condição: `REMOVE~="ALL" AND NOT UPGRADINGPRODUCTCODE`, então reparos, atualizações e autoatualizações nunca são bloqueados.
- **Verificação.** A senha informada é comparada em tempo constante com o valor da política. Para um valor guardado como `sha256:<hex>`, a senha informada passa antes por SHA-256 e é comparada com o hash guardado. A linha de comando e o script do Intune sempre levam a senha em texto simples; aspas duplas não são permitidas nela (o script termina com 87 se encontrar uma).
- **Elevação.** O `uninstall-check` precisa rodar elevado (Administrator ou SYSTEM). A chave de política só é legível por SYSTEM e Administrators, então um chamador sem elevação enxergaria "não configurado" e receberia um "permitido" enganoso; em vez disso o comando mostra um erro e termina com **5**. Códigos de saída: 0 permitido, 1 bloqueado (o MSI converte em 1603 e reverte), 5 sem elevação.
- **Proteção da chave.** Enquanto a política está habilitada, a cada ciclo o serviço chama `HardenPolicyKey`: `UninstallProtection` recebe uma DACL protegida (sem herança) com SYSTEM em controle total e Administrators somente leitura. O Policy CSP do Intune e o Group Policy gravam como SYSTEM, então continuam funcionando; um administrador que queira alterar o valor precisa antes assumir a propriedade.
- **Limpeza na desinstalação.** Após uma remoção autorizada, `CA_CleanupOnUninstall` (`cleanup-uninstall`) limpa os flags `StateFlags4242`, exclui `HKLM\SOFTWARE\WinAutoRepair` e `%ProgramData%\WinAutoRepair` e grava o evento 1021. Os logs do Intune permanecem para diagnóstico.
- **Alcance.** É resistência a adulteração, não uma barreira contra administradores locais; veja o [modelo de ameaças](../SECURITY.md#proteção-contra-desinstalação).

## Linha de comando

A CLI é o mesmo `WinAutoRepair.exe` do serviço. Ela nunca abre uma porta de rede: `trigger` e `update --now` gravam um flag na chave de estado e acordam o serviço por um comando personalizado do SCM (iniciando-o antes, se estiver parado).

| Comando | Elevação | O que faz | Código de saída |
|---|---|---|---|
| `status [--json]` | Não | Relatório da política efetiva, do estado e da autoatualização. Executar o programa sem argumentos em um console interativo faz o mesmo | 0 |
| `policy [--json]` | Não | A política efetiva em JSON. A senha de desinstalação nunca faz parte dela | 0 |
| `trigger` | Sim | Define `PendingServiceTrigger` e envia o comando 128 do SCM. O serviço executa um ciclo com o Operation mode efetivo, mesmo com a manutenção agendada desligada, sob as condições normais de energia e rede | 0, 1 (serviço inacessível), 5 |
| `run [--force] [--audit \| --repair-only \| --cleanup-only] [--verbose]` | Sim | Executa o ciclo no processo do console, sob o mesmo mutex global (se o serviço já estiver executando um ciclo, informa isso e não faz nada). Recusa-se a rodar quando *Enable automatic maintenance* não está habilitada, a menos que use `--force`; `--force` também ignora as condições de energia e rede. Os manipuladores da Limpeza de Disco são ignorados (não é o serviço SYSTEM). Ctrl+C cancela com segurança e mantém o checkpoint | 0, 1 (ciclo falhou, ou política não habilitada sem `--force`), 5 |
| `update [--check] [--json]` | Sim | Resolve a origem, baixa e verifica o pacote, nunca instala. Funciona mesmo que *Agent self-update* não esteja habilitada | 0 atual, 10 atualização disponível, 1 falha, 5 |
| `update --now` | Sim | Define o flag de atualização manual e envia o comando 130 do SCM; o serviço baixa, verifica e instala | 0, 1, 5 |
| `version`, `help` | Não | | 0 |
| `uninstall-check`, `cleanup-uninstall`, `service` | Interno | Chamados pelo MSI e pelo Gerenciador de Controle de Serviços. O `uninstall-check` também exige elevação (veja [Proteção contra desinstalação](#proteção-contra-desinstalação)) | |

Um comando desconhecido mostra um erro e termina com 2.

## Logs, resumo e eventos

Pasta: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs`, coletada pelo *Collect diagnostics* do Intune. Se não for possível gravar nela, o agente usa `%ProgramData%\WinAutoRepair\Logs`.

| Arquivo | Conteúdo |
|---|---|
| `WinAutoRepair.log` | Formato CMTrace, UTF-8 com BOM. Rotacionado aos 5 MB para `WinAutoRepair-yyyyMMdd-HHmmss.log`, 4 arquivos mantidos. `VerboseLogging` (política 1) acrescenta detalhes |
| `WinAutoRepair-DISM.log` | O log do próprio DISM, `/LogLevel:3`. Movido para um arquivo `.lo_` aos 10 MB (o dobro do limite do log principal) |
| `WinAutoRepair-SFC.log` | As linhas `[SR]` extraídas do `CBS.log` (UTF-8 com BOM, reescrito a cada execução do SFC, exceto que a segunda passada acrescenta; movido para um arquivo `.lo_` aos 10 MB) |
| `WinAutoRepair-Summary.json` | `schemaVersion` `3.0`: `generatedUtc`, `computerName`, `osVersion`, `agentVersion`, `lastRun` (resultado de cada etapa) e `status` |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Log detalhado do `msiexec` da última autoatualização |

**IDs de evento** (log Application, origem `WinAutoRepair`):

| ID | Significado |
|---|---|
| 1000 / 1001 / 1002 | Ciclo com sucesso / concluído com avisos / com falha |
| 1003 | Ciclo adiado (energia, rede ou reinício pendente), uma vez por motivo |
| 1004 | É necessário reiniciar; o agente não reinicia o dispositivo |
| 1010 | Ciclo iniciado |
| 1011 | Ciclo interrompido por desligamento ou parada do serviço; checkpoint salvo |
| 1020 | Serviço iniciado |
| 1021 | Produto desinstalado (estado removido) |
| 1022 / 1023 | Desinstalação bloqueada (senha ausente ou errada) / autorizada |
| 1030 | Atualização disponível (aviso) |
| 1031 | Autoatualização concluída |
| 1032 | Instalando a atualização |
| 1033 | Falha na autoatualização |
| 1034 | Pacote de atualização rejeitado pela verificação |

## Constantes do motor

Valores fixos (`EngineDefaults`, `WarConstants` e o laço do serviço). A maioria era opção de política na 2.x:

| Constante | Valor |
|---|---|
| Duração máxima de um ciclo | 480 min |
| Tentativas de retomada após uma interrupção | 3 |
| Espera após o boot antes de retomar ou fazer catch-up | 5 min |
| Idade máxima do catch-up | 30 dias |
| Tolerância de pontualidade de uma ocorrência | 20 min |
| Espaço livre mínimo na unidade do sistema para reparo | 1024 MB |
| Intervalo mínimo entre limpezas do repositório de componentes | 7 dias |
| Tempos máximos das ferramentas | DISM 150 min, SFC 120 min, `cleanmgr` 60 min, limpeza de componentes 120 min |
| Rotação de logs | 5 MB por arquivo, 4 arquivos |
| Limite do pacote de autoatualização | 100 MB |
| Ciclo do serviço | 30 s |
