[English](ARCHITECTURE.md) · **Português (Brasil)**

# Arquitetura

Este documento é para quem contribui com o código. Ele descreve como o código está organizado, as regras que o projeto segue e onde fazer uma alteração. A visão do administrador sobre o mesmo comportamento está na página da wiki [Como funciona](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Como-Funciona). As decisões maiores têm um registro próprio em [decisions](decisions), a começar por [por que o agente é escrito em C#](decisions/0001-csharp-or-rust.pt-BR.md).

## Regras de projeto

- **Uma só plataforma.** Windows 11 24H2 (build 26100) ou posterior, x64. O agente é um programa x64 em um pacote x64. As condições de inicialização do MSI garantem a versão do Windows; a CI confere que a instalação falha com 1603 em um build mais antigo e que o serviço roda como um processo x64.
- **A política é a única interface.** Tudo o que um administrador pode alterar é uma das dez políticas ADMX em `HKLM\SOFTWARE\Policies\WinAutoRepair`. O resto é constante em `EngineDefaults` (`Constants.cs`).
- **Silencioso.** O agente nunca exibe janela, nunca solicita nada e nunca reinicia o dispositivo.
- **Seguro por padrão quando os valores estão errados.** Números fora da faixa são ajustados ao limite mais próximo, valores malformados ou ausentes voltam aos padrões e **Disabled** se comporta como **Not configured**. Duas configurações falham fechadas, porque decidem qual código é instalado: uma origem de atualização malformada e um thumbprint de assinatura malformado bloqueiam todas as atualizações. O `PolicyWarnings` avisa o administrador sobre valores que não fazem o que parecem fazer.
- **Ocioso é ocioso.** Entre duas leituras da política, o serviço sempre descansa. Nada que continue pendente pode virar um loop sem pausa.
- **Sem dependências em tempo de execução.** O agente tem o .NET Framework 4.8 como destino, que já vem com o Windows 11. O JSON é lido e gravado por `MiniJson` e `SimpleJson`.
- **Núcleo testável.** Todo acesso ao Windows passa por interfaces, então o mecanismo roda em testes de unidade em qualquer sistema operacional.

## Projetos

| Projeto | Destino | Conteúdo |
|---|---|---|
| `src/WinAutoRepair.Core` | `net48` e .NET 10 (para os testes) | O mecanismo. Sem `Main` e sem código de serviço. |
| `src/WinAutoRepair.Agent` | `net48`, x64 | `WinAutoRepair.exe`: `Program.cs` (linha de comando) e `WinAutoRepairService.cs` (host do serviço e observador do Registro). |
| `installer` | WiX v5 | `Package.wxs`: arquivos, serviço, origem de eventos, condições de inicialização, ações personalizadas. |
| `ADMX` | | `WinAutoRepair.admx` e `en-US\WinAutoRepair.adml`. |
| `tests/WinAutoRepair.Core.Tests` | xUnit | Testes de unidade contra fakes das interfaces abaixo, no .NET Framework 4.8 e no .NET 10. |
| `tests/Integration.Windows.Tests.ps1` | Pester 5 | Testes de ponta a ponta em uma máquina Windows real, executados como SYSTEM na CI. |

## Mapa do código (`WinAutoRepair.Core`)

| Arquivo | Responsabilidade |
|---|---|
| **Política** | |
| `PolicyModel.cs` | As classes de política, `PolicySchemaField` (nome do valor, tipo, padrão e faixa de cada configuração) e `PolicyLoader`, que transforma os valores do Registro em um `EffectivePolicy`. |
| `PolicyWarnings.cs` | Encontra configurações que não fazem o que o administrador provavelmente espera. O log e o comando `policy` as mostram. |
| `PolicySettler.cs` | Segura uma política alterada até ela ficar igual por 10 segundos. |
| `Constants.cs` | Constantes do produto, `EngineDefaults` (tempos limite e limites), os nomes dos manipuladores da Limpeza de Disco por grupo e as dicas de erro do DISM. |
| **Decidir o que fazer** | |
| `AgentLoop.cs` | Uma passagem do serviço: ler a política e iniciar o que estiver na hora. |
| `MaintenanceOrchestrator.cs` | Seleção do plano (`SyncPolicyAndEvaluate`), as condições de uma execução, o ciclo (`TryExecuteCycle`), o JSON de resumo e o relatório de status. |
| `ScheduleCalculator.cs` | Ocorrências das seis frequências, o atraso aleatório determinístico e as descrições do agendamento. |
| `OccurrenceCoverage.cs` | Quais ocorrências agendadas já foram atendidas, pelo horário que elas mostram no relógio. Trata fusos horários, horário de verão e um relógio errado. Usado pela manutenção e pela autoatualização. |
| `SystemInspector.cs` | `ISystemInspector`: relógio, tempo ligado, ID do boot, energia, sessões em uso, rede limitada, reinicialização pendente, espaço livre e perfis. O `AwakeClock` mede os tempos limite sem o tempo de suspensão. |
| `BootSession.cs` | O ID da sessão atual do Windows, em uma chave volátil do Registro. |
| **Executar** | |
| `ToolRunners.cs` | `IToolExecutor`: executa o DISM, o SFC, o `chkdsk`, o `cleanmgr` e o limpador nativo. |
| `ToolOutcome.cs` | As linhas de comando das ferramentas e o que os resultados delas significam. |
| `SfcMessages.cs` | Lê as mensagens de resultado do `sfc.exe` nos arquivos de idioma do dispositivo, para entender o SFC em qualquer idioma de exibição. |
| `CleanmgrHandlers.cs` | Escolhe os manipuladores da Limpeza de Disco do Windows que a política permite. |
| `DiskCleaner.cs`, `SafeDelete.cs`, `FolderEntry.cs` | O limpador nativo: listas de alvos por grupo, enumeração de perfis, listagem e exclusão por handles, sem limite de tamanho de caminho e sem seguir links. |
| `PathExclusions.cs` | **Never clean these folders or files**: curingas e as variáveis de cada perfil de usuário. |
| `ProcessRunner.cs` | Processos filhos em um Job Object, com prioridade abaixo do normal, ocultos e com tempo limite. |
| `KeepAwake.cs` | A solicitação de energia que impede o Windows de suspender sozinho durante uma execução na tomada. |
| `ExecutionLock.cs` | O mutex `Global\WinAutoRepair.Execution` com uma DACL para SYSTEM e Administrators. |
| **Registrar** | |
| `StateStore.cs` | `IStateStore` sobre `HKLM\SOFTWARE\WinAutoRepair`. |
| `CycleCheckpoint.cs` | As etapas concluídas do ciclo em andamento, com os resultados delas. |
| `RunHistory.cs` | As dez últimas execuções. |
| `AtomicFile.cs` | Substitui o arquivo de resumo de uma só vez, para que ninguém o encontre ausente ou pela metade. |
| `Logging.cs` | `IWarLogger`: o log em formato CMTrace, a rotação e o log de eventos Application. |
| `CrashReport.cs` | O que o serviço grava (linha no log e evento 1024) quando um erro que ninguém tratou o encerra. |
| **Atualizar e remover** | |
| `SelfUpdate.cs`, `SelfUpdatePlatform.cs` | `SelfUpdateManager` (agendamento, novas tentativas, estado) e as partes de plataforma: `IUpdateTransport` (HTTPS e cópia de arquivo), `IUpdatePackageVerifier` (hash, Authenticode, propriedades do MSI) e `IUpdateInstaller` (`msiexec`). |
| `UninstallProtection.cs` | Verificação da senha para a ação personalizada do MSI e o hardening da chave de política. |

## Registro

**Política** (`HKLM\SOFTWARE\Policies\WinAutoRepair`, somente leitura): a chave raiz de **Enable automatic maintenance** e as subchaves `Schedule`, `OnDemand`, `Safeguards`, `UserActivity`, `Repair`, `Cleanup`, `LowDiskSpace`, `SelfUpdate` e `UninstallProtection`. A lista completa de valores é gerada em [POLICIES.pt-BR.md](POLICIES.pt-BR.md).

**Estado** (`HKLM\SOFTWARE\WinAutoRepair`, gravado pelo agente):

| Grupo | Valores |
|---|---|
| Ciclo atual | `RunState`, `CurrentStep`, `ActiveSteps`, `ResumeAttempts`, `ActiveStartedUtc`, `ActiveBootId`, `ActiveMode`, `ActiveReason`, `ActiveBypassSafeguards`, `ActiveOccurrenceUtc` |
| Última execução | `LastRunStartUtc`, `LastRunEndUtc`, `LastRunReason`, `LastRunResult`, `LastRunSummary`, `LastRunFreedBytes`, `LastRunRebootRequired`, `LastSuccessUtc`, `RunHistory` |
| Agendamento | `LastCoveredOccurrenceUtc`, `LastCoveredOccurrenceOffsetMinutes`, `ScheduleFingerprint`, `PolicyFingerprint`, `PolicyEnabled`, `LastPolicySyncUtc` |
| Espera | `LastDeferredReason`, `UserWaitSinceUtc`, `UserWaitReason`, `UserWaitOccurrenceUtc`, `BusySinceUtc`, `BusyUntilUtc`, `DeferredRepairSinceUtc`, `DeferredRepairBootId`, `DeferredOccurrenceUtc` |
| Solicitações e intervalos | `LastProcessedToken`, `PendingServiceTrigger`, `LastWinSxSCleanupUtc`, `LastCleanupUtc` |
| Serviço | `Version`, `FirstStartUtc`, `ServiceStartedUtc`, `InstallLocalAdmx` (gravado pelo MSI) |
| Autoatualização | `SelfUpdate*`: fingerprint do agendamento, ocorrência coberta, última verificação e resultado, versão disponível e em andamento, contadores de falhas e de novas tentativas, adiamento, solicitação manual |

Os scripts do Intune leem `LastRunResult`, `LastSuccessUtc`, `FirstStartUtc` e alguns outros pelo nome. Renomear um deles quebra os scripts, e uma atualização precisa entender os valores que a versão anterior deixou.

Uma reinicialização é detectada comparando `ActiveBootId` com o `Id` da subchave volátil `Session`. O Windows descarta uma chave volátil a cada reinicialização e a mantém na suspensão, na hibernação e na inicialização rápida, então nem uma correção do relógio nem um despertar parecem uma reinicialização.

## Loop do serviço e planos

O `WinAutoRepairService` executa uma thread de trabalho e uma thread que observa o Registro. A thread de trabalho faz uma passagem a cada 30 segundos, ou antes, quando o observador (`RegNotifyChangeKeyValue`, debounce de 400 ms), um evento de energia ou um código de controle personalizado (128 `trigger`, 130 `update --now`) aciona o evento de despertar. A cada passagem (`AgentLoop.RunPass`):

1. Carrega a política e, quando a proteção de desinstalação está ativada, faz na hora o hardening da chave dela.
2. Consulta uma instalação de autoatualização em andamento. Enquanto ela roda, nada mais acontece.
3. Espera até a política ficar 10 segundos sem mudar. A Política de Grupo e o Intune gravam valor por valor e podem remover tudo antes.
4. Pede um `PendingCyclePlan` ao `SyncPolicyAndEvaluate`. A ordem é: retomada, reparo após uma reinicialização adiada, token sob demanda, solicitação `trigger`, agendamento ou recuperação da execução perdida (catch-up), pouco espaço em disco. O agendamento exige **Enable automatic maintenance** e o último exige a política própria dele.
5. Executa o ciclo, a menos que uma condição o segure. Nesse caso, ou sem um plano, pede um plano de atualização ao `SelfUpdateManager.Evaluate`, então uma execução que espera por dias não bloqueia as atualizações.

Um erro dentro de uma passagem é registrado uma vez, com a pilha de chamadas, e a passagem seguinte continua. Um erro que ninguém trata, em qualquer thread, encerra o processo: o `CrashReport` grava o erro no log e gera o evento 1024, e as configurações de recuperação do serviço o iniciam de novo depois de um minuto. Um ciclo que estava em andamento é então registrado como falho, como depois de qualquer outro encerramento do processo sem reinicialização do Windows; assim, um defeito não repete o mesmo ciclo para sempre.

Uma alteração no agendamento (detectada por `ScheduleFingerprint`) toma a última ocorrência passada como base da ocorrência coberta, então um novo agendamento nunca é executado retroativamente. As ocorrências são comparadas pelo horário local ("quarta-feira 02:00"): o estado guarda o horário UTC e a diferença de fuso que valia naquele momento.

## Condições de uma execução

O `TryExecuteCycle` obtém o mutex global e então consulta o `IsHeldBack`:

- **Energia** (`PowerGate`): tomada, nível da bateria e Economia de bateria. Vale para toda execução que não ignora as condições, inclusive pelo console.
- **Usuário** (`UserActivityPolicy`): o dispositivo conta como em uso enquanto há uma sessão desbloqueada ativa e nos 5 minutos seguintes. A espera é contada desde o início, atravessa reinicializações e vai até a espera máxima da política. Não vale para `run`, em que há um administrador no console.

Um plano segurado continua pendente. O motivo é registrado no log uma vez, gera o evento 1003 e aparece no `status`.

## Ciclo e pontos de controle

As etapas dependem do modo: limpador nativo e `cleanmgr`, reparo (`RunRepair`: verificações de reinicialização pendente e de espaço livre, `chkdsk /scan` opcional, DISM e SFC com uma segunda passagem opcional) e limpeza do repositório de componentes. Cada etapa passa por `Checkpointed(stepId, ...)`, que grava `CurrentStep`, pula as etapas já concluídas e acrescenta o resultado da etapa a `ActiveSteps`, a menos que ela tenha falhado ou sido interrompida. Um ciclo retomado carrega esses resultados, toma as mesmas decisões e relata o trabalho completo.

O cancelamento tem duas origens. A parada ou o desligamento do serviço cancela o token: a ferramenta em execução é encerrada, `RunState` passa a `Interrupted` (evento 1011) e o plano é retomado após o próximo boot. Ctrl+C em uma execução no console marca o ciclo como `Cancelled` (código de saída 1223) e limpa o ponto de controle. Um ciclo ainda em `Running` em um novo boot é tratado como interrompido; um que continua em `Running` no mesmo boot depois que o processo desapareceu é marcado como `Failed`.

Uma limpeza por pouco espaço em disco é diferente de propósito: ela nunca altera `LastRun*` nem o arquivo de resumo, que descrevem a manutenção, e não é retomada.

## Autoatualização

O `SelfUpdateManager` cuida do agendamento, do estado e da política de novas tentativas e não depende da plataforma. Ele resolve um candidato a partir da origem (`UpdateFeedResolver`: URLs de download das versões do GitHub, um manifesto ou MSI via HTTPS, ou um compartilhamento), baixa o pacote por meio do `IUpdateTransport` para a pasta protegida `Updates`, verifica-o por meio do `IUpdatePackageVerifier` e o entrega ao `IUpdateInstaller`. Depois que o serviço reinicia, `ReconcileAfterStart` confirma a versão ou registra a falha. Falhas de confiança lançam `SecurityException` e nunca são repetidas antes da próxima janela.

## Instalador

O `Package.wxs` instala o serviço (LocalSystem, início automático atrasado, reinício em caso de falha, uma DACL sem direitos de controle definidos pelo usuário para logons interativos e de serviço), a origem de eventos, a cópia de referência dos modelos e, com `INSTALL_LOCAL_ADMX=1`, uma cópia em `C:\Windows\PolicyDefinitions`. Duas ações personalizadas adiadas rodam como SYSTEM:

- `CA_UninstallCheck` executa `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` na remoção (não em uma atualização). Um código de saída diferente de zero desfaz a remoção.
- `CA_CleanupOnUninstall` executa `cleanup-uninstall` depois que o serviço para, para remover a chave de estado, os valores `StateFlags4242` e os pacotes baixados.

O `UpgradeCode` nunca deve mudar: a autoatualização, o script de desinstalação do Intune e o `MajorUpgrade` dependem dele. Os nomes dos arquivos da versão também não podem mudar: os agentes já instalados procuram por eles.

## Testes

- **Testes de unidade.** O `SimulatedDevice` é um dispositivo com relógio, energia, sessões e espaço em disco que um teste pode alterar; o `UpdateRig` é o equivalente para a autoatualização. Os testes do sistema de arquivos, do Registro e do log usam os reais, em uma pasta ou chave própria.
- **Testes de ponta a ponta.** A CI os executa como SYSTEM no Windows Server 2025 (x64). Eles também rodam no Windows 11 em Arm, onde o Windows emula x64; uma falha ali aparece, mas não reprova a execução. Eles instalam a versão anterior publicada, deixam que ela se atualize para o novo build e então passam por limpeza, reparo, espera, retomada, autoatualização, proteção de desinstalação e remoção com as ferramentas reais.
- **Paridade das políticas.** O `CoreAndAdmxTests` falha quando o ADMX, o ADML, o esquema ou os números de versão divergem.

## Adicionar uma configuração

1. Adicione o elemento ao `WinAutoRepair.admx` e o rótulo e o texto de ajuda dele ao `en-US\WinAutoRepair.adml`.
2. Adicione a propriedade e o `PolicySchemaField` dela (padrão e faixa) em `PolicyModel.cs` e leia o valor no `PolicyLoader`. O padrão precisa ser o que o agente faz enquanto um administrador ainda usa modelos mais antigos.
3. Use a configuração no mecanismo e cubra-a com um teste de unidade. Se for possível gravar um valor que não faz nada ou que atrapalha, acrescente um aviso em `PolicyWarnings.cs`.
4. Descreva-a nos dois idiomas em `tools/New-PolicyReference.py` e execute `python3 tools/New-PolicyReference.py` para regenerar `docs/POLICIES.md` e `docs/POLICIES.pt-BR.md`. O comando `python3 tools/New-PolicyReference.py --check` falha enquanto eles estiverem desatualizados.
5. Atualize a página da wiki dessa política.

Nunca remova um elemento nem mude o namespace do ADMX: o Intune recusa um modelo alterado enquanto há perfis que o usam, e os perfis existentes se referem às configurações pelo nome.
