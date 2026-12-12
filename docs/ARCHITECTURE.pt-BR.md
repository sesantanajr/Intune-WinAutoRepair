[English](ARCHITECTURE.md) · **Português (Brasil)**

# Arquitetura

Este documento é para quem contribui com o código. Ele descreve como o código está organizado, as regras que o projeto segue e onde fazer uma alteração. A visão do administrador sobre o mesmo comportamento está na página da wiki [Como funciona](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Como-Funciona).

## Regras de projeto

- **Uma só plataforma.** Windows 11 24H2 (build 26100) ou posterior, 64 bits. As condições de inicialização do MSI garantem isso; a CI confere que a instalação falha com 1603 em um build mais antigo.
- **A política é a única interface.** Tudo o que um administrador pode alterar é uma das oito políticas ADMX em `HKLM\SOFTWARE\Policies\WinAutoRepair`. O resto é constante em `EngineDefaults` (`Constants.cs`).
- **Silencioso.** O agente nunca exibe janela, nunca solicita nada e nunca reinicia o dispositivo.
- **Seguro por padrão quando os valores estão errados.** Números fora da faixa são ajustados ao limite mais próximo, valores malformados ou ausentes voltam aos padrões e **Disabled** se comporta como **Not configured**.
- **Sem dependências em tempo de execução.** O agente tem o .NET Framework 4.8 como destino, que já vem com o Windows 11. O JSON é lido e gravado por `MiniJson` e `SimpleJson`.
- **Núcleo testável.** Todo acesso ao Windows passa por interfaces, então o mecanismo roda em testes de unidade em qualquer sistema operacional.

## Projetos

| Projeto | Destino | Conteúdo |
|---|---|---|
| `src/WinAutoRepair.Core` | `net48` e um .NET moderno (para os testes) | O mecanismo. Sem `Main` e sem código de serviço. |
| `src/WinAutoRepair.Agent` | `net48`, x64 | `WinAutoRepair.exe`: `Program.cs` (linha de comando) e `WinAutoRepairService.cs` (loop do serviço). |
| `installer` | WiX v5 | `Package.wxs`: arquivos, serviço, origem de eventos, condições de inicialização, ações personalizadas. |
| `ADMX` | | `WinAutoRepair.admx` e `en-US\WinAutoRepair.adml`. |
| `tests/WinAutoRepair.Core.Tests` | xUnit | Testes de unidade contra fakes das interfaces abaixo. |
| `tests/Integration.Windows.Tests.ps1` | Pester 5 | Testes de ponta a ponta em uma máquina Windows real, executados como SYSTEM na CI. |

## Mapa do código (`WinAutoRepair.Core`)

| Arquivo | Responsabilidade |
|---|---|
| `PolicyModel.cs` | As classes de política, `PolicySchemaField` (nome do valor, tipo, padrão e faixa de cada configuração) e `PolicyLoader`, que transforma os valores do Registro em um `EffectivePolicy`. |
| `Constants.cs` | Constantes do produto, `EngineDefaults` (tempos limite e limites), os nomes dos manipuladores da Limpeza de Disco por grupo e as dicas de erro do DISM. |
| `ScheduleCalculator.cs` | Ocorrências das seis frequências, o atraso aleatório determinístico e as descrições do agendamento. |
| `MaintenanceOrchestrator.cs` | Seleção do plano (`SyncPolicyAndEvaluate`), o ciclo (`ExecuteCycle`), pontos de controle, adiamentos, o JSON de resumo e o relatório de status. |
| `ToolRunners.cs` | `IToolExecutor`: executa o DISM, o SFC, o `cleanmgr` e o limpador nativo e transforma a saída deles em `StepExecutionResult`. |
| `DiskCleaner.cs`, `SafeDelete.cs` | O limpador nativo: listas de alvos por grupo, enumeração de perfis e exclusão vinculada a handle, que nunca segue links. |
| `ProcessRunner.cs` | Processos filhos em um Job Object, com prioridade abaixo do normal, ocultos e com tempo limite. |
| `SystemInspector.cs` | `ISystemInspector`: relógio, ID do boot, estado de energia, rede limitada, reinicialização pendente, espaço livre e perfis. |
| `ExecutionLock.cs` | O mutex `Global\WinAutoRepair.Execution` com uma DACL para SYSTEM e Administrators. |
| `SelfUpdate.cs`, `SelfUpdatePlatform.cs` | `SelfUpdateManager` (agendamento, novas tentativas, estado) e as partes de plataforma: `IUpdateTransport` (HTTPS e cópia de arquivo), `IUpdatePackageVerifier` (hash, Authenticode, propriedades do MSI) e `IUpdateInstaller` (`msiexec`). |
| `UninstallProtection.cs` | Verificação da senha para a ação personalizada do MSI e o hardening da chave de política. |
| `StateStore.cs` | `IStateStore` sobre `HKLM\SOFTWARE\WinAutoRepair`, mais auxiliares de ponto de controle. |
| `Logging.cs` | `IWarLogger`: o log em formato CMTrace, a rotação e o log de eventos Application. |

## Registro

**Política** (`HKLM\SOFTWARE\Policies\WinAutoRepair`, somente leitura): a chave raiz de **Enable automatic maintenance** e as subchaves `Schedule`, `OnDemand`, `Safeguards`, `Repair`, `Cleanup`, `SelfUpdate` e `UninstallProtection`. A lista completa de valores é gerada em [POLICIES.pt-BR.md](POLICIES.pt-BR.md).

**Estado** (`HKLM\SOFTWARE\WinAutoRepair`, gravado pelo agente):

| Grupo | Valores |
|---|---|
| Ciclo atual | `RunState`, `CurrentStep`, `CompletedSteps`, `ResumeAttempts`, `ActiveStartedUtc`, `ActiveBootId`, `ActiveMode`, `ActiveReason`, `ActiveBypassSafeguards`, `ActiveOccurrenceUtc` |
| Última execução | `LastRunStartUtc`, `LastRunEndUtc`, `LastRunReason`, `LastRunResult`, `LastRunSummary`, `LastRunFreedBytes`, `LastRunRebootRequired`, `LastSuccessUtc` |
| Agendamento | `LastCoveredOccurrenceUtc`, `ScheduleFingerprint`, `PolicyFingerprint`, `PolicyEnabled`, `LastPolicySyncUtc`, `LastDeferredReason` |
| Solicitações | `LastProcessedToken`, `PendingServiceTrigger`, `DeferredRepairSinceUtc`, `DeferredOccurrenceUtc`, `LastWinSxSCleanupUtc` |
| Serviço | `Version`, `FirstStartUtc`, `ServiceStartedUtc`, `InstallLocalAdmx` (gravado pelo MSI) |
| Autoatualização | `SelfUpdate*`: fingerprint do agendamento, última verificação e resultado, versão disponível e em andamento, contadores de falhas e de novas tentativas, adiamento, solicitação manual |

Uma reinicialização é detectada comparando `ActiveBootId` com o contador de boot do kernel (`PrefetchParameters\BootId`), tendo o horário do boot como alternativa.

## Loop do serviço e planos

O `WinAutoRepairService` executa uma thread de trabalho e uma thread que observa o Registro. A thread de trabalho repete o loop a cada 30 segundos, ou antes, quando o observador (`RegNotifyChangeKeyValue`, debounce de 400 ms), um evento de energia ou um código de controle personalizado (128 `trigger`, 130 `update --now`) aciona o evento de despertar. A cada passagem:

1. Carrega a política e, quando a proteção de desinstalação está ativada, faz o hardening da chave dela.
2. Consulta uma instalação de autoatualização em andamento. Enquanto ela roda, nada mais acontece.
3. Pede um `PendingCyclePlan` ao `SyncPolicyAndEvaluate`. A ordem é: retomada, reparo após uma reinicialização adiada, token sob demanda, solicitação `trigger`, agendamento ou recuperação da execução perdida (catch-up). Somente o último exige **Enable automatic maintenance**.
4. Executa o ciclo se houver um plano; caso contrário, pede um plano de atualização ao `SelfUpdateManager.Evaluate`.

Uma alteração no agendamento (detectada por `ScheduleFingerprint`) toma a última ocorrência passada como base da ocorrência coberta, então um novo agendamento nunca é executado retroativamente.

## Ciclo e pontos de controle

O `ExecuteCycle` obtém o mutex global, aplica a verificação de energia e executa as etapas do modo: limpador nativo e `cleanmgr`, reparo (`RunRepair`: verificações de reinicialização pendente e de espaço livre, DISM e SFC com uma segunda passagem opcional) e limpeza do repositório de componentes. Cada etapa passa por `Checkpointed(stepId, ...)`, que grava `CurrentStep`, pula as etapas que já estão em `CompletedSteps` e acrescenta a etapa a `CompletedSteps`, a menos que ela tenha falhado ou sido interrompida.

O cancelamento tem duas origens. A parada ou o desligamento do serviço cancela o token: a ferramenta em execução é encerrada, `RunState` passa a `Interrupted` (evento 1011) e o plano é retomado após o próximo boot. Ctrl+C em uma execução no console marca o ciclo como `Cancelled` (código de saída 1223) e limpa o ponto de controle. Um ciclo ainda em `Running` em um novo boot é tratado como interrompido; um que continua em `Running` no mesmo boot depois que o processo desapareceu é marcado como `Failed`.

## Autoatualização

O `SelfUpdateManager` cuida do agendamento, do estado e da política de novas tentativas e não depende da plataforma. Ele resolve um candidato a partir da origem (`UpdateFeedResolver`: URLs de download das versões do GitHub, um manifesto ou MSI via HTTPS, ou um compartilhamento), baixa o pacote por meio do `IUpdateTransport` para a pasta protegida `Updates`, verifica-o por meio do `IUpdatePackageVerifier` e o entrega ao `IUpdateInstaller`. Depois que o serviço reinicia, `ReconcileAfterStart` confirma a versão ou registra a falha. Falhas de confiança lançam `SecurityException` e nunca são repetidas antes da próxima janela.

## Instalador

O `Package.wxs` instala o serviço (LocalSystem, início automático atrasado, reinício em caso de falha, uma DACL sem direitos de controle definidos pelo usuário para logons interativos e de serviço), a origem de eventos, a cópia de referência dos modelos e, com `INSTALL_LOCAL_ADMX=1`, uma cópia em `C:\Windows\PolicyDefinitions`. Duas ações personalizadas adiadas rodam como SYSTEM:

- `CA_UninstallCheck` executa `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` na remoção (não em uma atualização). Um código de saída diferente de zero desfaz a remoção.
- `CA_CleanupOnUninstall` executa `cleanup-uninstall` depois que o serviço para, para remover a chave de estado, os valores `StateFlags4242` e os pacotes baixados.

O `UpgradeCode` nunca deve mudar: a autoatualização, o script de desinstalação do Intune e o `MajorUpgrade` dependem dele.

## Adicionar uma configuração

1. Adicione o elemento ao `WinAutoRepair.admx` e o rótulo e o texto de ajuda dele ao `en-US\WinAutoRepair.adml`.
2. Adicione a propriedade e o `PolicySchemaField` dela (padrão e faixa) em `PolicyModel.cs` e leia o valor no `PolicyLoader`.
3. Use a configuração no mecanismo e cubra-a com um teste de unidade. O `CoreAndAdmxTests` falha se o ADMX, o ADML e o esquema divergirem.
4. Execute `python3 tools/New-PolicyReference.py` para regenerar `docs/POLICIES.md` e `docs/POLICIES.pt-BR.md`. O comando `python3 tools/New-PolicyReference.py --check` falha enquanto eles estiverem desatualizados.
5. Atualize a página da wiki dessa política.
