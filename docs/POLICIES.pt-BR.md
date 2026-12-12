# Referência das políticas (ADMX/ADML)

> Gerado por `tools/New-PolicyReference.py` a partir de `ADMX/WinAutoRepair.admx` e `ADMX/en-US/WinAutoRepair.adml` (revisão 1.1). Não edite à mão. English version: [POLICIES.md](POLICIES.md).

O WinAutoRepair 1.1 tem **8 políticas** em uma única categoria, **Computer Configuration > Administrative Templates > WinAutoRepair** (no Intune: *Imported Administrative templates* > Computer Configuration > WinAutoRepair). São políticas de computador e gravam em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Os modelos exigem Windows 11, versão 24H2 ou posterior, com o agente WinAutoRepair instalado.

Só o ADML en-US é distribuído; por isso, o Intune e a Política de Grupo mostram os nomes em inglês usados abaixo.

## Convenções

- **Not configured** e **Disabled** se comportam do mesmo jeito nas oito políticas: valem os padrões internos. Em *Enable automatic maintenance*, *Run maintenance now*, *Agent self-update* e *Uninstall protection* isso significa que o recurso fica desligado.
- **Enabled** grava no Registro todas as configurações do formulário. Um valor ausente ou que não seja número volta ao padrão; números fora da faixa permitida são ajustados ao limite mais próximo.
- A coluna **Padrão** é o valor que o formulário mostra ao habilitar a política e o valor que o agente usa quando o valor do Registro não existe.
- Booleanos são `REG_DWORD` `1`/`0`, listas são `REG_DWORD` com o número indicado e caixas de texto são `REG_SZ`. O estado da própria política (*Enabled*/*Disabled*) é o `REG_DWORD` da primeira linha de cada tabela.
- O agente lê a política em tempo real: a mudança vale em segundos, sem reiniciar. `WinAutoRepair.exe policy` mostra os valores efetivos (a senha de desinstalação nunca é exibida).

## Visão geral

| # | Política | Chave do Registro (`HKLM\SOFTWARE\Policies\...`) | Finalidade |
|---|---|---|---|
| 1 | [Enable automatic maintenance](#enable-automatic-maintenance) | `WinAutoRepair` | Liga a manutenção agendada e escolhe o modo de operação (Full, Repair only, Disk cleanup only, Audit only). |
| 2 | [Maintenance schedule](#maintenance-schedule) | `WinAutoRepair\Schedule` | Quando a manutenção agendada roda: diariamente, semanalmente, a cada duas semanas, mensalmente ou a cada N horas, com atraso aleatório e catch-up. |
| 3 | [Run maintenance now (on demand)](#run-maintenance-now-on-demand) | `WinAutoRepair\OnDemand` | Executa a manutenção uma vez nos dispositivos de destino quando um novo run token é entregue. |
| 4 | [Power and network conditions](#power-and-network-conditions) | `WinAutoRepair\Safeguards` | Condições que um notebook precisa cumprir antes de uma execução ou de uma atualização começar: tomada, bateria mínima, Economia de bateria, redes limitadas. |
| 5 | [System repair (DISM and SFC)](#system-repair-dism-and-sfc) | `WinAutoRepair\Repair` | Reparo com DISM e SFC: de onde o DISM obtém a origem de reparo e se o Windows Update pode ser usado. |
| 6 | [Disk cleanup](#disk-cleanup) | `WinAutoRepair\Cleanup` | Quais grupos da limpeza de disco rodam (em todos os perfis de usuário), a idade mínima dos arquivos e os grupos destrutivos opcionais. |
| 7 | [Agent self-update](#agent-self-update) | `WinAutoRepair\SelfUpdate` | Permite que o agente se atualize a partir das versões publicadas no GitHub, de uma URL HTTPS ou de um compartilhamento de arquivos, com agendamento próprio. |
| 8 | [Uninstall protection](#uninstall-protection) | `WinAutoRepair\UninstallProtection` | Exige uma senha para desinstalar o agente (texto simples ou `sha256:<hex>`). |

## Enable automatic maintenance

*ID:* `WAR_Maintenance` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair`

Liga a manutenção agendada do agente WinAutoRepair.

- *Enabled*: o agente roda no agendamento definido em **Maintenance schedule** (padrão: quartas-feiras às 02:00, com atraso aleatório de até 30 minutos e uma execução de recuperação quando o dispositivo estava desligado).
- **Full**: primeiro a limpeza de disco (ela abre espaço para o reparo), depois `DISM /RestoreHealth` e `SFC /scannow`. É o modo recomendado.
- **Repair only**: DISM e SFC, sem limpeza. **Disk cleanup only**: sem DISM nem SFC. **Audit only**: `DISM /ScanHealth`, `SFC /verifyonly` e uma estimativa do espaço que a limpeza liberaria. Nada é alterado.
- **Verbose logging** acrescenta ao log cada linha de saída do DISM e do SFC e cada pasta limpa. Use só para diagnóstico.
- *Disabled* ou *Not configured*: nenhuma execução agendada. O serviço continua instalado e ainda processa **Run maintenance now**, a autoatualização e a proteção de desinstalação.
- Logs: `%ProgramData%\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair.log` (formato CMTrace) e `WinAutoRepair-Summary.json`. Eventos: log Application, origem `WinAutoRepair`.
- O agente nunca reinicia o dispositivo. Quando um reparo precisa de reinicialização, ele gera o evento 1004 e informa isso no resumo.

**Comportamento além do texto de ajuda**

- `WinAutoRepair.exe trigger` inicia um ciclo no serviço com o Operation mode efetivo mesmo quando esta política não está habilitada, sob as condições normais de energia e rede. `WinAutoRepair.exe run` em um console se recusa a rodar se esta política não estiver habilitada, a menos que você acrescente `--force`.
- A manutenção agendada e as demais origens de um ciclo compartilham um único mutex: só um ciclo roda por vez em um dispositivo.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Operation mode | `OperationMode` | REG_DWORD | 1 = Full: disk cleanup, then repair (DISM + SFC)<br>2 = Repair only (DISM + SFC)<br>3 = Disk cleanup only<br>4 = Audit only (report, change nothing) | 1 = Full: disk cleanup, then repair (DISM + SFC) |
| Verbose logging (troubleshooting) | `VerboseLogging` | REG_DWORD | 1 / 0 | 0 (desmarcado) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
Turns on scheduled maintenance by the WinAutoRepair agent.

Enabled: the agent runs on the schedule set in "Maintenance schedule" (default: Wednesdays at 02:00 with a random delay of up to 30 minutes, and a catch-up run after the device was off).

Operation mode:
- Full: disk cleanup first (it frees room for the repair), then DISM /RestoreHealth and SFC /scannow. Recommended.
- Repair only: DISM and SFC, no cleanup.
- Disk cleanup only: no DISM or SFC.
- Audit only: DISM /ScanHealth, SFC /verifyonly and an estimate of the space cleanup would free. Nothing is changed.

Verbose logging adds every DISM/SFC output line and every cleaned folder to the log. Use it for troubleshooting only.

Disabled or Not configured: no scheduled runs. The service stays installed and still processes "Run maintenance now", self-update and uninstall protection.

Logs: %ProgramData%\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair.log (CMTrace format) and WinAutoRepair-Summary.json. Events: Application log, source WinAutoRepair.

The agent never restarts the device. When a repair needs a restart it raises event 1004 and reports it in the summary.
```

</details>

## Maintenance schedule

*ID:* `WAR_Schedule` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\Schedule`

Define quando a manutenção agendada roda. Só vale enquanto **Enable automatic maintenance** estiver habilitada.

- *Enabled*: usa os valores abaixo. *Disabled* ou *Not configured*: semanal, às quartas-feiras às 02:00, atraso aleatório de até 30 minutos e catch-up ligado.
- **Frequency**: *Daily* roda todo dia no horário definido; *Weekly*, em cada dia marcado; *Every two weeks*, em cada dia marcado, em semanas alternadas; *Monthly, on a day of the month*, com os dias 29 a 31 rodando no último dia dos meses mais curtos; *Monthly, on the Nth checked weekday*, por exemplo na terceira quarta-feira ou na última sexta-feira; *Every N hours*, ancorado na hora e no minuto definidos.
- Se um agendamento semanal ou do N-ésimo dia da semana ficar sem nenhum dia marcado, vale a quarta-feira.
- **Random delay**: cada dispositivo soma um atraso fixo entre 0 e este valor, para que o parque de dispositivos não comece no mesmo minuto. Com *Every N hours*, o atraso fica limitado à metade do intervalo.
- **Catch-up**: se o dispositivo estava desligado ou suspenso no horário agendado, a manutenção começa 5 minutos depois do próximo boot ou da saída da suspensão (ocorrências com mais de 30 dias são ignoradas). Sem catch-up, a ocorrência perdida espera a próxima.
- Alterar o agendamento ou habilitar a manutenção nunca inicia uma execução para uma ocorrência que já passou: a primeira execução é a próxima ocorrência.

**Comportamento além do texto de ajuda**

- Uma ocorrência conta como no horário durante os 20 minutos seguintes ao início com atraso aleatório. Depois disso, ela vira um catch-up, que espera o atraso de 5 minutos após o boot (e é ignorado quando tem mais de 30 dias ou quando o catch-up está desligado).
- Uma execução agendada interrompida por reinicialização, desligamento ou parada do serviço é retomada depois do próximo boot, sob as condições normais de energia e rede.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Configured` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Frequency | `Frequency` | REG_DWORD | 1 = Daily<br>2 = Weekly (on the checked days)<br>3 = Every two weeks (on the checked days)<br>4 = Monthly, on a day of the month<br>5 = Monthly, on the Nth checked weekday<br>6 = Every N hours | 2 = Weekly (on the checked days) |
| Hour (0-23, device local time) | `Hour` | REG_DWORD | 0 – 23 | 2 |
| Minute (0-59) | `Minute` | REG_DWORD | 0 – 59 | 0 |
| Days (uma caixa por dia da semana) | `Sunday`, `Monday`, `Tuesday`, `Wednesday`, `Thursday`, `Friday`, `Saturday` | REG_DWORD | 1 / 0 | Wednesday marcado |
| Day of the month (Monthly; 29-31 run on the last day in shorter months) | `DayOfMonth` | REG_DWORD | 1 – 31 | 15 |
| Week of the month (Nth weekday) | `MonthlyWeekOrdinal` | REG_DWORD | 1 = First<br>2 = Second<br>3 = Third<br>4 = Fourth<br>5 = Last | 3 = Third |
| Interval in hours (Every N hours, 1-168) | `IntervalHours` | REG_DWORD | 1 – 168 | 24 |
| Random delay per device, in minutes (0-240, spreads the load) | `RandomJitterMinutes` | REG_DWORD | 0 – 240 | 30 |
| Run as soon as possible if the device was off or asleep at the scheduled time | `CatchUpIfMissed` | REG_DWORD | 1 / 0 | 1 (marcado) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
When scheduled maintenance runs. Used only while "Enable automatic maintenance" is enabled.

Enabled: uses the values below.
Disabled or Not configured: Weekly on Wednesday at 02:00, random delay up to 30 minutes, catch-up on.

Frequencies:
- Daily: every day at the set time.
- Weekly: on each checked day.
- Every two weeks: on each checked day, in alternate weeks.
- Monthly, on a day of the month: day 29-31 runs on the last day in shorter months.
- Monthly, on the Nth checked weekday: for example the third Wednesday, or the last Friday.
- Every N hours: anchored at the set hour and minute.
If a weekly or Nth-weekday schedule has no day checked, Wednesday is used.

Random delay: each device adds a fixed delay between 0 and this value, so a fleet does not start at the same minute. With "Every N hours" the delay is capped at half the interval.

Catch-up: if the device was off or asleep at the scheduled time, maintenance starts 5 minutes after the next boot or wake-up (occurrences older than 30 days are skipped). Without catch-up, a missed occurrence waits for the next one.

Changing the schedule, or enabling maintenance, never starts a run for an occurrence that is already in the past: the first run is the next occurrence.
```

</details>

## Run maintenance now (on demand)

*ID:* `WAR_OnDemand` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\OnDemand`

Inicia uma execução de manutenção nos dispositivos de destino assim que eles recebem a política, sem esperar o agendamento. Funciona mesmo quando **Enable automatic maintenance** não está habilitada.

- *Enabled*: cada novo valor de **Run token** inicia exatamente uma execução por dispositivo. Para rodar de novo mais tarde, troque o token (por exemplo `INC-1234` ou `2026-12-11-A`). O mesmo token nunca roda duas vezes.
- **Scope**: o que a execução faz (as mesmas opções de **Operation mode**).
- **Ignore power and network conditions**: roda mesmo na bateria abaixo do mínimo, com a Economia de bateria ligada, em rede limitada, com reinicialização pendente ou com menos de 1 GB livre na unidade do sistema. Use só em incidentes urgentes.
- *Disabled* ou *Not configured*: nenhuma execução sob demanda.
- Uso típico: atribua a política a um grupo de dispositivos afetados, defina um token e confira o `WinAutoRepair-Summary.json` ou a saída da remediação do Intune.

**Comportamento além do texto de ajuda**

- **Ignore power and network conditions** também ignora o adiamento do reparo por reinicialização pendente, a verificação de 1024 MB livres na unidade do sistema e a regra de só verificar em redes limitadas.
- Se uma execução iniciada com essa opção for interrompida (parada do serviço, desligamento, reinicialização), ela é retomada depois da reinicialização com o mesmo bypass. Uma execução agendada é retomada sob as condições normais.
- O dispositivo registra o token assim que a execução começa; por isso, uma execução interrompida é retomada sozinha em vez de recomeçar do zero. O dispositivo compara o token só com o último que executou: use um valor novo a cada execução.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Run token (change it to run again) | `RunToken` | REG_SZ | texto, até 128 caracteres | (vazio) |
| Scope | `Scope` | REG_DWORD | 1 = Full: disk cleanup, then repair (DISM + SFC)<br>2 = Repair only (DISM + SFC)<br>3 = Disk cleanup only<br>4 = Audit only (report, change nothing) | 1 = Full: disk cleanup, then repair (DISM + SFC) |
| Ignore power and network conditions for this run | `BypassSafeguards` | REG_DWORD | 1 / 0 | 0 (desmarcado) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
Starts one maintenance run on the targeted devices as soon as they receive the policy, without waiting for the schedule. It works even when "Enable automatic maintenance" is not enabled.

Enabled: each new value of "Run token" starts exactly one run per device. To run again later, change the token (for example INC-1234 or 2026-12-11-A). The same token never runs twice.

Scope: what the run does (same options as Operation mode).

Ignore power and network conditions: runs even on battery below the minimum, with Battery Saver on, on a metered network, with a restart pending, or with less than 1 GB free on the system drive. Use it for urgent incidents only.

Disabled or Not configured: no on-demand runs.

Typical use: assign to a group of affected devices, set a token, and check WinAutoRepair-Summary.json or the Intune remediation output.
```

</details>

## Power and network conditions

*ID:* `WAR_Safeguards` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\Safeguards`

Condições que um notebook ou tablet precisa cumprir antes de a manutenção ou a autoatualização começar. Desktops sem bateria sempre rodam.

- *Enabled*: usa os valores abaixo. *Disabled* ou *Not configured*: roda na bateria quando a carga é de pelo menos 20%, não espera a Economia de bateria e não baixa arquivos de reparo do DISM em redes limitadas.
- **Require AC power**: espera até o carregador ser conectado. **Minimum battery charge**: na bateria, espera a carga chegar a este valor (0 = sem mínimo). **Pause while Battery Saver is on**: espera enquanto a Economia de bateria do Windows (Economia de energia) estiver ligada.
- **Do not download repair files on metered networks**: em uma conexão limitada (celular, hotspot ou uma rede Wi-Fi/Ethernet marcada como limitada), o DISM só verifica (`/ScanHealth`) em vez de baixar conteúdo de reparo. Uma origem de reparo local configurada em **System repair** continua sendo usada. A autoatualização nunca baixa nada em rede limitada, seja qual for esta opção.
- Uma execução adiada começa sozinha quando a condição deixa de existir (conectar o carregador acorda o serviço na hora). Os adiamentos são registrados uma vez e geram o evento 1003.

**Comportamento além do texto de ajuda**

- Essas condições valem para toda execução (agendada, sob demanda, `WinAutoRepair.exe trigger`, execução retomada), a menos que a execução as ignore: **Run maintenance now** com *Ignore power and network conditions*, e `run --force`.
- Uma autoatualização agendada sempre espera uma rede não limitada e respeita as condições de tomada e bateria, seja qual for a opção de rede limitada. `WinAutoRepair.exe update --now` ignora as duas.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Configured` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Require AC power | `RequireAcPower` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Minimum battery charge on battery, % (0-100, 0 = no minimum) | `MinBatteryPercent` | REG_DWORD | 0 – 100 | 20 |
| Pause while Battery Saver is on | `PauseOnBatterySaver` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Do not download repair files on metered networks | `SkipDismOnMeteredNetwork` | REG_DWORD | 1 / 0 | 1 (marcado) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
Conditions a laptop or tablet must meet before maintenance or a self-update starts. Desktops without a battery always run.

Enabled: uses the values below.
Disabled or Not configured: runs on battery when the charge is at least 20%, does not wait for Battery Saver, and does not download DISM repair files on metered networks.

Require AC power: waits until the charger is connected.
Minimum battery charge: on battery, waits until the charge reaches this value (0 = no minimum).
Pause while Battery Saver is on: waits while Windows Battery Saver (Energy Saver) is on.
Do not download repair files on metered networks: on a metered connection (cellular, hotspot, or a Wi-Fi/Ethernet network marked as metered), DISM only scans (/ScanHealth) instead of downloading repair content. A local repair source configured in "System repair" is still used. Self-update never downloads on a metered network, whatever this setting says.

A deferred run starts automatically when the condition clears (plugging in the charger wakes the service immediately). Deferrals are logged once and raise event 1003.
```

</details>

## System repair (DISM and SFC)

*ID:* `WAR_Repair` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\Repair`

Define de onde o DISM obtém os arquivos necessários para reparar o repositório de componentes do Windows.

- Todo reparo executa, nesta ordem: `DISM /Online /Cleanup-Image /RestoreHealth`, que repara o repositório de componentes (WinSxS); `SFC /scannow`, que repara os arquivos protegidos do sistema a partir do repositório já reparado; e uma segunda passada do SFC quando a primeira reparou arquivos ou não conseguiu reparar todos.
- Com uma reinicialização pendente, o reparo é adiado e roda sozinho depois do próximo boot.
- *Enabled*: usa a origem de reparo abaixo. *Disabled* ou *Not configured*: o DISM baixa o conteúdo de reparo do Windows Update (ou do WSUS, ou da origem definida pela política do Windows "Specify settings for optional component installation and component repair").
- **Repair source**: uma imagem montada ou compartilhada da mesma build e edição do Windows, por exemplo `WIM:\\server\share\install.wim:3`, `ESD:\\server\share\install.esd:6` ou `\\server\share\mount\Windows`. Separe várias origens com ponto e vírgula.
- **Use only the repair source**: acrescenta `/LimitAccess`, e o DISM nunca contata o Windows Update. Use em redes sem acesso à internet.

**Comportamento além do texto de ajuda**

- A origem de reparo e *Use only the repair source* valem só para `DISM /RestoreHealth`. As execuções que só verificam (*Audit only* e redes limitadas) nunca as usam.
- O DISM roda com `/English`, `/LogLevel:3` e, no reparo e na limpeza do repositório de componentes, `/NoRestart`. O agente nunca reinicia o dispositivo: quando o reparo deixa uma reinicialização pendente, ele gera o evento 1004.
- O reparo falha em vez de começar quando a unidade do sistema tem menos de 1024 MB livres, a menos que a execução ignore as condições de energia e rede.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Configured` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Repair source (optional) | `RepairSource` | REG_SZ | texto, até 1024 caracteres | (vazio) |
| Use only the repair source (never Windows Update) | `LimitAccess` | REG_DWORD | 1 / 0 | 0 (desmarcado) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
Where DISM gets the files it needs to repair the Windows component store.

Every repair runs, in order:
1. DISM /Online /Cleanup-Image /RestoreHealth: repairs the component store (WinSxS).
2. SFC /scannow: repairs protected system files from the repaired store.
3. A second SFC pass when the first one repaired files or could not repair all of them.
If a restart is pending, the repair is deferred and runs automatically after the next boot.

Enabled: uses the repair source below.
Disabled or Not configured: DISM downloads repair content from Windows Update (or WSUS / the source set by the "Specify settings for optional component installation and component repair" Windows policy).

Repair source: a mounted or shared image of the same Windows build and edition, for example:
  WIM:\\server\share\install.wim:3
  ESD:\\server\share\install.esd:6
  \\server\share\mount\Windows
Separate several sources with a semicolon.

Use only the repair source: adds /LimitAccess so DISM never contacts Windows Update. Use it on networks without internet access.
```

</details>

## Disk cleanup

*ID:* `WAR_Cleanup` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\Cleanup`

Define o que a limpeza de disco remove. Ela limpa todos os perfis de usuário do dispositivo, não só o da conta que a executa, e nunca segue links simbólicos nem junctions. Arquivos em uso são ignorados.

- *Enabled*: usa as caixas de seleção abaixo. *Disabled* ou *Not configured*: todos os grupos ficam ligados, exceto **Previous Windows installation**, **Old driver packages** e **Reset base**.
- **Temporary files**: `Windows\Temp`, `Windows\SystemTemp`, a pasta Temp de cada usuário e das contas de serviço do sistema, restos de instalação e do Chkdsk.
- **Browser caches**: caches do Microsoft Edge, Google Chrome, Brave e Firefox (Cache, Code Cache, caches de GPU e de shaders), o cache WebView do novo Teams e o INetCache, de todos os usuários. Cookies, senhas, histórico e extensões nunca são tocados.
- **Windows Update files and component store cleanup**: o cache de download de atualizações (só quando o Windows Update está ocioso e não há reinicialização pendente), a Otimização de Entrega e o BranchCache. Também roda `DISM /StartComponentCleanup`, no máximo uma vez a cada 7 dias.
- **Error reports, crash dumps and setup logs**: filas do Relatório de Erros do Windows, despejos de memória de todos os usuários, minidumps, `MEMORY.DMP`, live kernel reports e logs de instalação e de upgrade do Windows.
- **System caches**: caches de miniaturas e de ícones, caches de shaders do DirectX e da GPU (NVIDIA, AMD, Intel), o histórico de verificação do Microsoft Defender e o conteúdo do RetailDemo.
- **Recycle Bin**: itens excluídos há mais de N dias, de todos os usuários e de todas as unidades fixas (0 = tudo).
- **Previous Windows installation**: `Windows.old` e restos de upgrade do Windows. Depois disso, não é mais possível voltar à versão anterior do Windows.
- **Old driver packages**: versões antigas de drivers no repositório de drivers (driver store).
- **Reset base**: acrescenta `/ResetBase` à limpeza de componentes. Libera mais espaço, mas as atualizações instaladas não podem mais ser desinstaladas.
- **Keep temporary, cache and log files newer than N days**: arquivos temporários, de cache e de log mais novos que este número de dias são preservados (0 = qualquer idade). Os caches de miniaturas e de ícones são recriados pelo Windows e sempre são limpos.

**Comportamento além do texto de ajuda**

- O limpador nativo cobre todos os perfis do dispositivo (contas locais, de domínio e do Entra ID, com sessão aberta ou não), as pastas temporárias do Windows e das contas de serviço do sistema e a Lixeira de todas as unidades fixas. Ele roda onde o ciclo rodar, inclusive em um `WinAutoRepair.exe run` no console.
- Os manipuladores da Limpeza de Disco do Windows (`cleanmgr /sagerun:4242`) dos grupos marcados rodam **somente dentro do serviço SYSTEM**. Um `run` no console os ignora ("Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger').") e ainda executa o limpador nativo e a limpeza do repositório de componentes. *Previous Windows installation* e *Old driver packages* não têm limpador nativo; por isso, só têm efeito quando o serviço executa o ciclo: pelo agendamento, por **Run maintenance now** ou por `trigger`.
- A limpeza do repositório de componentes (`DISM /StartComponentCleanup`, mais `/ResetBase` quando habilitado) roda depois do reparo, no máximo a cada 7 dias, nunca com reinicialização pendente e só em ciclos que incluem limpeza (*Full* ou *Disk cleanup only*, não *Audit only*) enquanto *Windows Update files* ou *Reset base* estiver marcado.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Configured` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Temporary files | `TempFiles` | REG_DWORD | 1 / 0 | 1 (marcado) |
| Browser caches | `BrowserCaches` | REG_DWORD | 1 / 0 | 1 (marcado) |
| Windows Update files and component store cleanup | `WindowsUpdateFiles` | REG_DWORD | 1 / 0 | 1 (marcado) |
| Error reports, crash dumps and setup logs | `ErrorReportsAndLogs` | REG_DWORD | 1 / 0 | 1 (marcado) |
| System caches (thumbnails, shaders, Defender history) | `SystemCaches` | REG_DWORD | 1 / 0 | 1 (marcado) |
| Recycle Bin | `RecycleBin` | REG_DWORD | 1 / 0 | 1 (marcado) |
| Recycle Bin: remove items deleted more than N days ago (0-365, 0 = all) | `RecycleBinMinAgeDays` | REG_DWORD | 0 – 365 | 30 |
| Previous Windows installation (Windows.old; removes rollback) | `PreviousWindowsInstallation` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Old driver packages | `DriverPackages` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Reset base of the component store (updates can no longer be uninstalled) | `ResetBase` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Keep temporary, cache and log files newer than N days (0-30) | `MinFileAgeDays` | REG_DWORD | 0 – 30 | 2 |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
What disk cleanup removes. It cleans every user profile on the device, not only the profile of the account running it, and never follows symbolic links or junctions. Files in use are skipped.

Enabled: uses the checkboxes below.
Disabled or Not configured: every group is on except "Previous Windows installation", "Old driver packages" and "Reset base".

Groups:
- Temporary files: Windows\Temp, Windows\SystemTemp, the Temp folder of every user and of the system service accounts, setup and Chkdsk leftovers.
- Browser caches: Microsoft Edge, Google Chrome, Brave and Firefox caches (Cache, Code Cache, GPU and shader caches), the new Teams WebView cache and INetCache, for every user. Cookies, passwords, history and extensions are never touched.
- Windows Update files: the update download cache (only when Windows Update is idle and no restart is pending), Delivery Optimization and BranchCache. Also runs DISM /StartComponentCleanup at most once every 7 days.
- Error reports and logs: Windows Error Reporting queues, crash dumps of every user, minidumps, MEMORY.DMP, live kernel reports, setup and upgrade logs.
- System caches: thumbnail and icon caches, DirectX and GPU shader caches (NVIDIA, AMD, Intel), Microsoft Defender scan history and RetailDemo content.
- Recycle Bin: items deleted more than N days ago, for every user and every fixed drive (0 = everything).
- Previous Windows installation: Windows.old and upgrade leftovers. After this, rolling back to the previous Windows version is no longer possible.
- Old driver packages: older versions of drivers in the driver store.
- Reset base: adds /ResetBase to the component cleanup. Frees more space, but installed updates can no longer be uninstalled.

Minimum file age: temporary, cache and log files newer than this number of days are kept (0 = any age). Thumbnail and icon caches are rebuilt by Windows and are always cleaned.
```

</details>

## Agent self-update

*ID:* `WAR_SelfUpdate` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\SelfUpdate`

Mantém o próprio agente atualizado: o serviço baixa o novo `WinAutoRepair.msi`, verifica o pacote e o instala em modo silencioso, no seu próprio agendamento.

- *Enabled*: consulta a origem no agendamento abaixo (padrão: semanal, às terças-feiras às 12:00, atraso aleatório de até 120 minutos, catch-up ligado). A primeira verificação acontece no próximo horário agendado, nunca na hora. Se um agendamento semanal ou do N-ésimo dia da semana ficar sem nenhum dia marcado, vale a terça-feira; com *Every N hours*, o atraso aleatório fica limitado à metade do intervalo.
- *Disabled* ou *Not configured*: o agente não se atualiza (implante as novas versões pelo Intune). Um administrador ainda pode executar `WinAutoRepair.exe update --now` em um dispositivo.
- **Source** (vazio = versões oficiais no GitHub): `owner/repository` ou `https://github.com/owner/repository`, a versão mais recente de um repositório do GitHub (por exemplo, um fork); `https://server/path/WinAutoRepair-update.json` ou `https://server/path/WinAutoRepair.msi`, o seu próprio servidor web (somente HTTPS); `\\server\share\WinAutoRepair` ou `D:\Packages`, um compartilhamento de arquivos ou uma pasta local com o MSI e o `SHA256SUMS.txt` (ou `WinAutoRepair.msi.sha256`).
- Os downloads usam o proxy WinHTTP do dispositivo (`netsh winhttp set proxy`) com as credenciais da conta de computador; sem proxy configurado, usam a detecção automática de proxy.
- **Pin to version**: instala exatamente esta versão (por exemplo, `1.1.1`) e permanece nela. Vazio = a versão estável mais recente.
- **Signer certificate thumbprint**: quando definido, só é instalado um MSI com assinatura Authenticode válida deste certificado. É obrigatório quando a origem não publica um hash SHA-256 para o pacote.
- Todo pacote é verificado antes da instalação: o hash SHA-256 publicado com ele (`WinAutoRepair-update.json`, `SHA256SUMS.txt` ou um arquivo `.sha256`) ou, sem hash, o certificado do assinante fixado; o `ProductName` e o `UpgradeCode` do MSI; e uma versão mais nova que a instalada (ou igual à versão fixada). Um pacote sem hash e sem assinante fixado é rejeitado.
- O MSI fica em `C:\Program Files\WinAutoRepair\Updates`, pasta em que só SYSTEM e Administrators podem gravar. A atualização espera enquanto a manutenção roda, segue as configurações de bateria de **Power and network conditions**, nunca usa rede limitada e é confirmada depois que o serviço reinicia (eventos 1030 a 1034). Instalar uma versão mais antiga nunca é permitido.

**Comportamento além do texto de ajuda**

- Antes de o `msiexec` rodar, o pacote precisa passar em todas as verificações: integridade (um SHA-256 que confere, vindo do manifesto, do `SHA256SUMS.txt` ou de um arquivo `.sha256`; quando a origem não publica hash, uma assinatura Authenticode válida do certificado fixado em *Signer certificate thumbprint*, porque uma assinatura sozinha não é aceita; quando há um thumbprint definido, a assinatura é verificada além do hash); `ProductName` (`WinAutoRepair`), `UpgradeCode` e `ProductVersion` do MSI (igual à versão anunciada); e a regra de versão (mais nova que a instalada, ou a versão fixada; nunca um downgrade). Um pacote sem hash e sem assinante fixado é rejeitado com: *no integrity evidence: the source publishes no SHA-256 for the package (manifest, SHA256SUMS.txt or a .sha256 file) and the policy sets no signer thumbprint.*
- As versões oficiais não têm assinatura Authenticode; por isso, com a origem padrão, a evidência é o SHA-256 publicado na mesma versão. Para fixar um assinante, assine o MSI com o seu próprio certificado e use uma origem sob seu controle.
- `WinAutoRepair.exe update --check` (baixa e verifica, nunca instala) e `update --now` funcionam mesmo quando esta política não está habilitada. `update --now` ignora as condições de energia e de rede limitada, mas ainda espera enquanto um ciclo de manutenção roda.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Source (empty = official GitHub releases) | `Source` | REG_SZ | texto, até 1024 caracteres | (vazio) |
| Pin to version (empty = latest) | `TargetVersion` | REG_SZ | texto, até 32 caracteres | (vazio) |
| Signer certificate thumbprint (optional) | `SignerThumbprint` | REG_SZ | texto, até 128 caracteres | (vazio) |
| Frequency | `Frequency` | REG_DWORD | 1 = Daily<br>2 = Weekly (on the checked days)<br>3 = Every two weeks (on the checked days)<br>4 = Monthly, on a day of the month<br>5 = Monthly, on the Nth checked weekday<br>6 = Every N hours | 2 = Weekly (on the checked days) |
| Hour (0-23, device local time) | `Hour` | REG_DWORD | 0 – 23 | 12 |
| Minute (0-59) | `Minute` | REG_DWORD | 0 – 59 | 0 |
| Days (uma caixa por dia da semana) | `Sunday`, `Monday`, `Tuesday`, `Wednesday`, `Thursday`, `Friday`, `Saturday` | REG_DWORD | 1 / 0 | Tuesday marcado |
| Day of the month (Monthly; 29-31 run on the last day in shorter months) | `DayOfMonth` | REG_DWORD | 1 – 31 | 1 |
| Week of the month (Nth weekday) | `MonthlyWeekOrdinal` | REG_DWORD | 1 = First<br>2 = Second<br>3 = Third<br>4 = Fourth<br>5 = Last | 2 = Second |
| Interval in hours (Every N hours, 1-168) | `IntervalHours` | REG_DWORD | 1 – 168 | 24 |
| Random delay per device, in minutes (0-240, spreads the load) | `RandomJitterMinutes` | REG_DWORD | 0 – 240 | 120 |
| Run as soon as possible if the device was off or asleep at the scheduled time | `CatchUpIfMissed` | REG_DWORD | 1 / 0 | 1 (marcado) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
Keeps the agent itself up to date: the service downloads the new WinAutoRepair.msi, verifies it, and installs it silently on its own schedule.

Enabled: checks the source on the schedule below (default: weekly on Tuesday at 12:00, random delay up to 120 minutes, catch-up on). The first check is the next scheduled time, never an immediate one. If a weekly or Nth-weekday schedule has no day checked, Tuesday is used; with "Every N hours" the random delay is capped at half the interval.
Disabled or Not configured: the agent does not update itself (deploy new versions with Intune instead). An administrator can still run "WinAutoRepair.exe update --now" on a device.

Source (leave empty for the official releases on GitHub):
- owner/repository or https://github.com/owner/repository: latest release of a GitHub repository (for example a fork).
- https://server/path/WinAutoRepair-update.json or https://server/path/WinAutoRepair.msi: your own web server (HTTPS only).
- \\server\share\WinAutoRepair or D:\Packages: a file share or local folder with the MSI and SHA256SUMS.txt (or WinAutoRepair.msi.sha256).
Downloads use the device's WinHTTP proxy (netsh winhttp set proxy) with the computer account's credentials; without one, automatic proxy detection.

Pin to version: installs exactly this version (for example 1.1.1) and stays on it. Empty = latest stable.

Signer certificate thumbprint: when set, only an MSI with a valid Authenticode signature from this certificate is installed. Required when the source publishes no SHA-256 hash for the package.

Every package is checked before installation: the SHA-256 hash published with it (WinAutoRepair-update.json, SHA256SUMS.txt or a .sha256 file) or, without a hash, the pinned signer certificate; the MSI's ProductName and UpgradeCode; and a version newer than the installed one (or equal to the pinned version). A package with neither a hash nor a pinned signer is rejected. The MSI is staged in C:\Program Files\WinAutoRepair\Updates, which only SYSTEM and Administrators can write to. The update waits while maintenance runs, follows the battery settings of "Power and network conditions", never uses a metered network, and is confirmed after the service restarts (events 1030-1034). Installing an older version is never allowed.
```

</details>

## Uninstall protection

*ID:* `WAR_UninstallProtection` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection`

Bloqueia a remoção do agente WinAutoRepair a menos que a senha de desinstalação seja informada.

- *Enabled* com senha: `msiexec /x`, **Settings** > **Apps** e **Programs and Features** falham (a alteração é revertida e o evento 1022 é gerado), a menos que a senha seja passada: `msiexec /x {ProductCode} UNINSTALL_PASSWORD="your password" /qn` ou, no comando de desinstalação de um aplicativo Win32 do Intune, `powershell.exe -ExecutionPolicy Bypass -File Uninstall-WinAutoRepair.ps1 -Password "your password"`. Upgrades (um MSI mais novo, a autoatualização) nunca são bloqueados.
- *Disabled* ou *Not configured*: o agente pode ser desinstalado normalmente. Outra forma de desinstalar em massa é desabilitar esta política para o grupo, esperar a política ser aplicada e então desinstalar.
- **Password**: de preferência o hash SHA-256 da senha, no formato `sha256:<64 caracteres hexadecimais>`, para que a senha em texto simples nunca fique gravada nos dispositivos (a Política de Grupo também guarda uma cópia dos valores da política no `Registry.pol`). A senha em texto simples também funciona. Para calcular o hash no PowerShell: `'sha256:' + (-join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes('your password')) | ForEach-Object { $_.ToString('x2') }))`. Não use aspas duplas na senha.
- O serviço restringe esta chave do Registro a SYSTEM (controle total) e Administrators (somente leitura). Isso protege contra usuários e remoções acidentais; não é uma barreira de segurança contra administradores locais.

**Comportamento além do texto de ajuda**

- A verificação roda dentro do MSI como uma ação personalizada adiada, executada como SYSTEM (`WinAutoRepair.exe uninstall-check`). Executado manualmente, esse comando exige um prompt elevado e, sem ele, termina com código 5.
- Só uma política *Enabled* com senha não vazia fica ativa. O script de desinstalação do Intune localiza o produto pelo `UpgradeCode` fixo e termina com código 87 quando a senha contém aspas duplas.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Uninstall password (or sha256:&lt;hex&gt;) | `Password` | REG_SZ | texto, até 128 caracteres | (vazio) |

<details>
<summary>Texto de ajuda completo (como aparece no Intune e na Política de Grupo)</summary>

```text
Blocks removal of the WinAutoRepair agent unless the uninstall password is supplied.

Enabled with a password: "msiexec /x", Settings > Apps and "Programs and Features" fail (the change is rolled back and event 1022 is raised) unless the password is passed:
  msiexec /x {ProductCode} UNINSTALL_PASSWORD="your password" /qn
or, for an Intune Win32 app uninstall command:
  powershell.exe -ExecutionPolicy Bypass -File Uninstall-WinAutoRepair.ps1 -Password "your password"
Upgrades (a newer MSI, self-update) are never blocked.

Disabled or Not configured: the agent can be uninstalled normally. Another way to mass-uninstall is to disable this policy for the group, wait for the policy to apply, then uninstall.

Password: preferably its SHA-256 hash, written as sha256:<64 hex characters>, so the plain password is never stored on devices (Group Policy also keeps a copy of policy values in Registry.pol). The plain password also works. To compute the hash in PowerShell:
  'sha256:' + (-join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes('your password')) | ForEach-Object { $_.ToString('x2') }))
Do not use double quotes in the password.

The service restricts this registry key to SYSTEM and Administrators (read only). This protects against users and accidental removal; it is not a security boundary against local administrators.
```

</details>

---

Veja também: [ARCHITECTURE.pt-BR.md](ARCHITECTURE.pt-BR.md) para saber como o agente aplica estas configurações e [SECURITY.pt-BR.md](../SECURITY.pt-BR.md) para a proteção de desinstalação e o modelo de confiança da autoatualização.
