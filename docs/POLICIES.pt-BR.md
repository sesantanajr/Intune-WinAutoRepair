# Referência das políticas (ADMX/ADML)

> Gerado por `tools/New-PolicyReference.py` a partir de `ADMX/WinAutoRepair.admx` e `ADMX/en-US/WinAutoRepair.adml` (revisão 3.0). Não edite à mão. English version: [POLICIES.md](POLICIES.md).

O WinAutoRepair 3.0 tem **8 políticas** em uma única categoria, **Configuração do Computador > Modelos Administrativos > WinAutoRepair** (no Intune: *Imported Administrative templates* > Computer Configuration > WinAutoRepair). São políticas de computador e gravam em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Os modelos exigem Windows 11, versão 24H2 ou posterior, com o agente WinAutoRepair instalado.

Os modelos têm apenas o ADML en-US, então o Intune e o Group Policy mostram os nomes em inglês usados abaixo; por isso os **nomes das políticas e das opções permanecem em inglês** neste guia. O ADML pt-BR da série 2.x foi removido na 3.0.

## Convenções

- **Not configured** e **Disabled** se comportam do mesmo jeito nas oito políticas: valem os padrões internos. Em *Enable automatic maintenance*, *Run maintenance now*, *Agent self-update* e *Uninstall protection* isso significa que o recurso fica desligado.
- **Enabled** grava no registro todas as configurações do formulário. Um valor ausente ou que não seja número volta ao padrão; números fora da faixa permitida são ajustados para o limite da faixa.
- A coluna **Padrão** é o valor que o formulário mostra ao habilitar a política e o valor que o agente usa quando o valor do registro não existe.
- Booleanos são `REG_DWORD` `1`/`0`, listas são `REG_DWORD` com o número indicado e caixas de texto são `REG_SZ`. O estado da própria política (*Enabled*/*Disabled*) é o `REG_DWORD` da primeira linha de cada tabela.
- O agente lê a política em tempo real: a mudança vale em segundos, sem reiniciar. `WinAutoRepair.exe policy` mostra os valores efetivos (a senha de desinstalação nunca é exibida).

## Visão geral

| # | Política | Chave de registro (`HKLM\SOFTWARE\Policies\...`) | Finalidade |
|---|---|---|---|
| 1 | [Enable automatic maintenance](#enable-automatic-maintenance) | `WinAutoRepair` | Liga a manutenção agendada e escolhe o modo de operação (Full, Repair only, Disk cleanup only, Audit only). |
| 2 | [Maintenance schedule](#maintenance-schedule) | `WinAutoRepair\Schedule` | Quando a manutenção agendada roda: diária, semanal, quinzenal, mensal ou a cada N horas, com atraso aleatório e catch-up. |
| 3 | [Run maintenance now (on demand)](#run-maintenance-now-on-demand) | `WinAutoRepair\OnDemand` | Executa a manutenção uma vez nos dispositivos alvo quando um novo run token é entregue. |
| 4 | [Power and network conditions](#power-and-network-conditions) | `WinAutoRepair\Safeguards` | Condições de energia e rede: tomada, bateria mínima, Economia de Bateria, redes limitadas. |
| 5 | [System repair (DISM and SFC)](#system-repair-dism-and-sfc) | `WinAutoRepair\Repair` | Reparo DISM e SFC: de onde o DISM obtém os arquivos de reparo e se o Windows Update pode ser usado. |
| 6 | [Disk cleanup](#disk-cleanup) | `WinAutoRepair\Cleanup` | Quais grupos de limpeza de disco rodam (em todos os perfis de usuário), idade mínima dos arquivos e os grupos opcionais destrutivos. |
| 7 | [Agent self-update](#agent-self-update) | `WinAutoRepair\SelfUpdate` | Permite que o agente se atualize sozinho a partir das versões do GitHub, de uma URL HTTPS ou de um compartilhamento, com agenda própria. |
| 8 | [Uninstall protection](#uninstall-protection) | `WinAutoRepair\UninstallProtection` | Exige uma senha para desinstalar o agente (texto simples ou `sha256:<hex>`). |

## Enable automatic maintenance

*ID:* `WAR_Maintenance` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair`

Liga a manutenção agendada do agente WinAutoRepair.

- **Full**: limpeza de disco primeiro (abre espaço para o reparo) e depois `DISM /RestoreHealth` e `SFC /scannow`. É o modo recomendado.
- **Repair only**: só DISM e SFC. **Disk cleanup only**: só a limpeza. **Audit only**: `DISM /ScanHealth`, `SFC /verifyonly` e uma estimativa do espaço que a limpeza liberaria, sem alterar nada.
- *Enabled*: o agente roda conforme a política **Maintenance schedule** (padrão: quartas-feiras às 02:00, atraso aleatório de até 30 minutos e execução de recuperação depois de o dispositivo ficar desligado).
- *Disabled* ou *Not configured*: não há execuções agendadas. O serviço continua instalado e ainda processa **Run maintenance now (on demand)**, a autoatualização e a proteção contra desinstalação.
- **Verbose logging** grava cada linha de saída do DISM/SFC e cada pasta limpa no log. Use só para diagnóstico.
- O agente nunca reinicia o dispositivo. Quando um reparo precisa de reinício, ele registra o evento 1004 e informa no resumo (`WinAutoRepair-Summary.json`).

**Comportamento além do texto de ajuda**

- `WinAutoRepair.exe trigger` inicia um ciclo no serviço com o Operation mode efetivo mesmo que esta política não esteja habilitada, sob as condições normais de energia e rede. `WinAutoRepair.exe run` em um console se recusa a rodar se esta política não estiver habilitada, a menos que você acrescente `--force`.
- A manutenção agendada e as demais origens de um ciclo compartilham um único mutex: só um ciclo roda por vez em um dispositivo.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Operation mode | `OperationMode` | REG_DWORD | 1 = Full: disk cleanup, then repair (DISM + SFC)<br>2 = Repair only (DISM + SFC)<br>3 = Disk cleanup only<br>4 = Audit only (report, change nothing) | 1 = Full: disk cleanup, then repair (DISM + SFC) |
| Verbose logging (troubleshooting) | `VerboseLogging` | REG_DWORD | 1 / 0 | 0 (desmarcado) |

<details>
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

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

- *Disabled* ou *Not configured*: semanal, às quartas-feiras, 02:00, atraso aleatório de até 30 minutos, catch-up ligado.
- **Frequency**: Daily; Weekly e Every two weeks (nos dias marcados); Monthly, on a day of the month (dias 29 a 31 rodam no último dia dos meses mais curtos); Monthly, on the Nth checked weekday (por exemplo, a terceira quarta-feira ou a última sexta-feira); Every N hours (ancorado na hora e minuto definidos).
- **Random delay**: cada dispositivo soma um atraso fixo entre 0 e este valor, para que a frota não comece no mesmo minuto.
- **Catch-up**: se o dispositivo estava desligado ou suspenso no horário, a manutenção começa 5 minutos depois do próximo boot ou retomada (ocorrências com mais de 30 dias são ignoradas). Sem catch-up, a ocorrência perdida espera a próxima.
- Alterar a agenda nunca dispara uma execução para uma ocorrência que já passou.
- Horários são sempre no horário local do dispositivo.

**Comportamento além do texto de ajuda**

- Uma ocorrência está "no horário" por 20 minutos depois do início com atraso aleatório. Depois disso ela é um catch-up, que espera o atraso de 5 minutos depois do boot (e é ignorado quando tem mais de 30 dias ou quando o catch-up está desligado).
- Uma execução agendada interrompida por reinício, desligamento ou parada do serviço é retomada depois do próximo boot, sob as condições normais de energia e rede.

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
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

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

Random delay: each device adds a fixed delay between 0 and this value, so a fleet does not start at the same minute.

Catch-up: if the device was off or asleep at the scheduled time, maintenance starts 5 minutes after the next boot or wake-up (occurrences older than 30 days are skipped). Without catch-up, a missed occurrence waits for the next one.

Changing the schedule never starts a run for an occurrence that is already in the past.
```

</details>

## Run maintenance now (on demand)

*ID:* `WAR_OnDemand` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\OnDemand`

Inicia uma execução de manutenção nos dispositivos alvo assim que recebem a política, sem esperar a agenda. Funciona mesmo com **Enable automatic maintenance** desabilitada.

- Cada novo valor de **Run token** inicia exatamente uma execução por dispositivo. Para rodar de novo, mude o token (por exemplo `INC-1234` ou `2026-12-11-A`). O mesmo token nunca roda duas vezes.
- **Scope**: o que a execução faz (as mesmas opções de **Operation mode**).
- **Ignore power and network conditions** executa mesmo na bateria abaixo do mínimo, com Battery Saver, em rede limitada ou com reinício pendente. Use só em incidentes urgentes.
- Uso típico: atribuir a um grupo de dispositivos afetados, definir um token e conferir `WinAutoRepair-Summary.json` ou a saída da remediação do Intune.

**Comportamento além do texto de ajuda**

- **Ignore power and network conditions** também ignora o adiamento do reparo por reinício pendente, a verificação de 1024 MB livres na unidade do sistema e a regra de somente verificar em redes limitadas.
- Se uma execução iniciada com essa opção for interrompida (parada do serviço, desligamento, reinício), ela é retomada depois do reinício com o mesmo bypass. Uma execução agendada é retomada sob as condições normais.
- O token fica registrado no dispositivo assim que a execução começa; por isso uma execução interrompida é retomada sozinha e o mesmo token nunca é iniciado de novo.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Run token (change it to run again) | `RunToken` | REG_SZ | texto, até 128 caracteres | (vazio) |
| Scope | `Scope` | REG_DWORD | 1 = Full: disk cleanup, then repair (DISM + SFC)<br>2 = Repair only (DISM + SFC)<br>3 = Disk cleanup only<br>4 = Audit only (report, change nothing) | 1 = Full: disk cleanup, then repair (DISM + SFC) |
| Ignore power and network conditions for this run | `BypassSafeguards` | REG_DWORD | 1 / 0 | 0 (desmarcado) |

<details>
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

```text
Starts one maintenance run on the targeted devices as soon as they receive the policy, without waiting for the schedule. It works even when "Enable automatic maintenance" is not enabled.

Enabled: each new value of "Run token" starts exactly one run per device. To run again later, change the token (for example INC-1234 or 2026-12-11-A). The same token never runs twice.

Scope: what the run does (same options as Operation mode).

Ignore power and network conditions: runs even on battery below the minimum, with Battery Saver on, on a metered network, or with a restart pending. Use it for urgent incidents only.

Disabled or Not configured: no on-demand runs.

Typical use: assign to a group of affected devices, set a token, and check WinAutoRepair-Summary.json or the Intune remediation output.
```

</details>

## Power and network conditions

*ID:* `WAR_Safeguards` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\Safeguards`

Condições que notebooks e tablets precisam cumprir antes de uma manutenção ou autoatualização começar. Desktops sem bateria sempre rodam.

- *Disabled* ou *Not configured*: roda na bateria quando a carga é de pelo menos 20%, não espera a Economia de Bateria e pula o download de reparo do DISM em redes limitadas.
- **Require AC power** espera o carregador. **Minimum battery charge** espera a carga atingir o valor (0 = sem mínimo). **Pause while Battery Saver is on** espera enquanto a Economia de Bateria do Windows estiver ligada.
- **Do not download repair files or updates on metered networks**: em rede limitada (celular, hotspot ou rede marcada como limitada), o DISM só verifica (`/ScanHealth`) em vez de baixar conteúdo de reparo, e a autoatualização espera. Uma fonte de reparo local definida em **System repair (DISM and SFC)** continua sendo usada.
- Uma execução adiada começa sozinha quando a condição deixa de valer (conectar o carregador acorda o serviço na hora). Cada adiamento é registrado uma vez e gera o evento 1003.

**Comportamento além do texto de ajuda**

- Essas condições valem para toda execução (agendada, sob demanda, `WinAutoRepair.exe trigger`, execução retomada), a menos que a execução as ignore: **Run maintenance now** com *Ignore power and network conditions* e `run --force`.
- Uma autoatualização agendada sempre espera uma rede sem limite de dados e respeita as condições de tomada e bateria, qualquer que seja a caixa de rede limitada. `WinAutoRepair.exe update --now` ignora as duas.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Configured` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Require AC power | `RequireAcPower` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Minimum battery charge on battery, % (0-100, 0 = no minimum) | `MinBatteryPercent` | REG_DWORD | 0 – 100 | 20 |
| Pause while Battery Saver is on | `PauseOnBatterySaver` | REG_DWORD | 1 / 0 | 0 (desmarcado) |
| Do not download repair files or updates on metered networks | `SkipDismOnMeteredNetwork` | REG_DWORD | 1 / 0 | 1 (marcado) |

<details>
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

```text
Conditions a laptop or tablet must meet before maintenance or a self-update starts. Desktops without a battery always run.

Enabled: uses the values below.
Disabled or Not configured: runs on battery when the charge is at least 20%, does not wait for Battery Saver, and skips the DISM repair download on metered networks.

Require AC power: waits until the charger is connected.
Minimum battery charge: on battery, waits until the charge reaches this value (0 = no minimum).
Pause while Battery Saver is on: waits while Windows Battery Saver (Energy Saver) is on.
Do not download repair files on metered networks: on a metered connection (cellular, hotspot, or a Wi-Fi/Ethernet network marked as metered), DISM only scans (/ScanHealth) instead of downloading repair content, and self-update waits. A local repair source configured in "System repair" is still used.

A deferred run starts automatically when the condition clears (plugging in the charger wakes the service immediately). Deferrals are logged once and raise event 1003.
```

</details>

## System repair (DISM and SFC)

*ID:* `WAR_Repair` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\Repair`

Define de onde o DISM obtém os arquivos necessários para reparar o repositório de componentes do Windows.

- Todo reparo executa, em ordem: `DISM /Online /Cleanup-Image /RestoreHealth`; `SFC /scannow`; e uma segunda passada do SFC quando a primeira reparou arquivos ou não conseguiu reparar tudo.
- Com reinício pendente, o reparo é adiado e roda sozinho depois do próximo boot.
- *Disabled* ou *Not configured*: o DISM baixa o conteúdo de reparo do Windows Update (ou do WSUS / da origem definida pela política do Windows "Specify settings for optional component installation and component repair").
- **Repair source**: imagem montada ou compartilhada da mesma build e edição do Windows, por exemplo `WIM:\\servidor\compartilhamento\install.wim:3`, `ESD:\\servidor\compartilhamento\install.esd:6` ou `\\servidor\compartilhamento\mount\Windows`. Separe várias origens com ponto e vírgula.
- **Use only the repair source** acrescenta `/LimitAccess`: o DISM nunca contata o Windows Update. Use em redes sem acesso à internet.

**Comportamento além do texto de ajuda**

- A origem de reparo e *Use only the repair source* valem somente para `DISM /RestoreHealth`. As execuções que só verificam (*Audit only* e redes limitadas) nunca as usam.
- O DISM roda com `/English`, `/LogLevel:3` e, no reparo e na limpeza do repositório de componentes, `/NoRestart`. O agente nunca reinicia o dispositivo: quando o reparo deixa um reinício pendente, ele gera o evento 1004.
- O reparo falha em vez de começar quando a unidade do sistema tem menos de 1024 MB livres, a menos que a execução ignore as condições de energia e rede.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Configured` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Repair source (optional) | `RepairSource` | REG_SZ | texto, até 1024 caracteres | (vazio) |
| Use only the repair source (never Windows Update) | `LimitAccess` | REG_DWORD | 1 / 0 | 0 (desmarcado) |

<details>
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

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

Define o que a limpeza de disco remove. Ela limpa **todos os perfis de usuário** do dispositivo, não só o da conta que a executa, nunca segue links simbólicos nem junctions e ignora arquivos em uso.

- *Disabled* ou *Not configured*: todos os grupos ficam ligados, exceto **Previous Windows installation**, **Old driver packages** e **Reset base**.
- **Temporary files**, **Browser caches** (Edge, Chrome, Brave, Firefox, cache do novo Teams e INetCache; cookies, senhas, histórico e extensões nunca são tocados), **Windows Update files and component store cleanup**, **Error reports, crash dumps and setup logs**, **System caches** (miniaturas, ícones, shaders, histórico do Defender) e **Recycle Bin**.
- **Recycle Bin** remove itens excluídos há mais de N dias, de todos os usuários e de todas as unidades fixas (0 = tudo).
- **Previous Windows installation** remove `Windows.old` e restos de atualização; depois disso não é mais possível voltar à versão anterior do Windows. **Old driver packages** remove versões antigas de drivers do driver store. **Reset base** acrescenta `/ResetBase` à limpeza do repositório de componentes: libera mais espaço, mas as atualizações instaladas não podem mais ser desinstaladas.
- **Keep temporary, cache and log files newer than N days**: arquivos temporários, de cache e de log mais novos que este número de dias são preservados (0 = qualquer idade). Caches de miniaturas e ícones são recriados pelo Windows e sempre são limpos.
- A limpeza do repositório de componentes (`DISM /StartComponentCleanup`) roda no máximo a cada 7 dias, depois do reparo, e nunca com reinício pendente.

**Comportamento além do texto de ajuda**

- O limpador nativo cobre todos os perfis do dispositivo (contas locais, de domínio e do Entra ID, com sessão aberta ou não), as pastas temporárias do Windows e das contas de serviço do sistema e a Lixeira de todas as unidades fixas. Ele roda onde o ciclo rodar, inclusive em um `WinAutoRepair.exe run` no console.
- Os manipuladores da Limpeza de Disco do Windows (`cleanmgr /sagerun:4242`) dos grupos marcados rodam **somente dentro do serviço SYSTEM**. Um `run` no console os ignora ("Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger').") e ainda executa o limpador nativo e a limpeza do repositório de componentes. *Previous Windows installation* e *Old driver packages* não têm limpador nativo; por isso só têm efeito quando o serviço executa o ciclo: pela agenda, por **Run maintenance now** ou por `trigger`.
- A limpeza do repositório de componentes (`DISM /StartComponentCleanup`, mais `/ResetBase` quando habilitado) roda depois do reparo, no máximo a cada 7 dias, nunca com reinício pendente e só em ciclos que incluem limpeza (*Full* ou *Disk cleanup only*, não *Audit only*) enquanto *Windows Update files* ou *Reset base* estiver marcado.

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
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

```text
What disk cleanup removes. It cleans every user profile on the device, not only the profile of the account running it, and never follows symbolic links or junctions. Files in use are skipped.

Enabled: uses the checkboxes below.
Disabled or Not configured: every group is on except "Previous Windows installation", "Driver packages" and "Reset base".

Groups:
- Temporary files: Windows\Temp, Windows\SystemTemp, the Temp folder of every user and of the system service accounts, setup and Chkdsk leftovers.
- Browser caches: Microsoft Edge, Google Chrome, Brave and Firefox caches (Cache, Code Cache, GPU and shader caches), the new Teams WebView cache and INetCache, for every user. Cookies, passwords, history and extensions are never touched.
- Windows Update files: the update download cache (only when Windows Update is idle and no restart is pending), Delivery Optimization and BranchCache. Also runs DISM /StartComponentCleanup at most once every 7 days.
- Error reports and logs: Windows Error Reporting queues, crash dumps of every user, minidumps, MEMORY.DMP, live kernel reports, setup and upgrade logs.
- System caches: thumbnail and icon caches, DirectX and GPU shader caches (NVIDIA, AMD, Intel), Microsoft Defender scan history and RetailDemo content.
- Recycle Bin: items deleted more than N days ago, for every user and every fixed drive (0 = everything).
- Previous Windows installation: Windows.old and upgrade leftovers. After this, rolling back to the previous Windows version is no longer possible.
- Driver packages: older versions of drivers in the driver store.
- Reset base: adds /ResetBase to the component cleanup. Frees more space, but installed updates can no longer be uninstalled.

Minimum file age: temporary, cache and log files newer than this number of days are kept (0 = any age). Thumbnail and icon caches are rebuilt by Windows and are always cleaned.
```

</details>

## Agent self-update

*ID:* `WAR_SelfUpdate` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\SelfUpdate`

Mantém o próprio agente atualizado: o serviço baixa o novo `WinAutoRepair.msi`, verifica e instala em silêncio, na agenda própria.

- *Disabled* ou *Not configured*: o agente nunca se atualiza (implante novas versões pelo Intune).
- **Source** (vazio = versões oficiais no GitHub): `owner/repositório` ou `https://github.com/owner/repositório` (última versão de um repositório, por exemplo um fork); `https://servidor/caminho/WinAutoRepair-update.json` ou `.../WinAutoRepair.msi` (seu servidor web, somente HTTPS); `\\servidor\compartilhamento\WinAutoRepair` ou `D:\Pacotes` (compartilhamento ou pasta local com o MSI e o `SHA256SUMS.txt`). Usa o proxy configurado no dispositivo.
- **Pin to version** instala exatamente essa versão e permanece nela (vazio = a mais recente estável).
- **Signer certificate thumbprint**: quando definido, só é instalado um MSI com assinatura Authenticode válida desse certificado.
- Todo pacote é verificado antes da instalação: hash SHA-256 da versão, `ProductName` e `UpgradeCode` do MSI e versão mais nova que a instalada (ou igual à versão fixada). A atualização espera enquanto a manutenção roda, respeita **Power and network conditions** e é confirmada após o serviço reiniciar (eventos 1030 a 1034). Instalar uma versão mais antiga nunca é permitido.
- A agenda de autoatualização usa os mesmos campos de **Maintenance schedule**, com padrões próprios (semanal, terça-feira às 12:00, atraso aleatório de até 120 minutos, catch-up ligado).

**Comportamento além do texto de ajuda**

- Antes de o `msiexec` rodar, o pacote precisa passar por: SHA-256 conferido (de `SHA256SUMS.txt`, de um arquivo `.sha256` ou do manifesto) e/ou assinatura Authenticode válida; `ProductName` (`WinAutoRepair`), `UpgradeCode` e `ProductVersion` do MSI (igual à versão anunciada); e a regra de versão (mais nova que a instalada, ou a versão fixada; nunca um rebaixamento). Sem hash nem assinatura, o pacote é rejeitado com: *no integrity evidence: publish SHA256SUMS.txt (or a .sha256 file) next to the MSI, use a manifest with the SHA-256, or sign the package and set the signer thumbprint.*
- As versões oficiais não têm assinatura Authenticode; com a origem padrão a evidência é o SHA-256 publicado na mesma versão. Para fixar um assinante, assine o MSI com o seu certificado e use uma origem sob seu controle.
- `WinAutoRepair.exe update --check` (baixa e verifica, nunca instala) e `update --now` funcionam mesmo que esta política não esteja habilitada. `update --now` ignora as condições de energia e de rede limitada, mas ainda espera enquanto uma manutenção roda.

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
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

```text
Keeps the agent itself up to date: the service downloads the new WinAutoRepair.msi, verifies it, and installs it silently on its own schedule.

Enabled: checks the source on the schedule below (default: weekly on Tuesday at 12:00, random delay up to 120 minutes, catch-up on).
Disabled or Not configured: the agent never updates itself (deploy new versions with Intune instead).

Source (leave empty for the official releases on GitHub):
- owner/repository or https://github.com/owner/repository: latest release of a GitHub repository (for example a fork).
- https://server/path/WinAutoRepair-update.json or https://server/path/WinAutoRepair.msi: your own web server (HTTPS only).
- \\server\share\WinAutoRepair or D:\Packages: a file share or local folder with the MSI and SHA256SUMS.txt.
The proxy configured on the device (WinHTTP or system proxy) is used.

Pin to version: installs exactly this version (for example 3.0.1) and stays on it. Empty = latest stable.

Signer certificate thumbprint: when set, only an MSI with a valid Authenticode signature from this certificate is installed.

Every package is checked before installation: SHA-256 hash from the release, ProductName and UpgradeCode of the MSI, and a version newer than the installed one (or equal to the pinned version). The update waits while maintenance runs, respects "Power and network conditions", and is confirmed after the service restarts (events 1030-1034). Installing an older version is never allowed.
```

</details>

## Uninstall protection

*ID:* `WAR_UninstallProtection` &nbsp;·&nbsp; *Chave:* `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection`

Bloqueia a remoção do agente WinAutoRepair sem a senha de desinstalação.

- *Enabled* com senha: `msiexec /x`, Configurações > Aplicativos e Programas e Recursos falham (a alteração é revertida e o evento 1022 é gerado) a menos que a senha seja informada: `msiexec /x {ProductCode} UNINSTALL_PASSWORD="sua senha" /qn` ou, no comando de desinstalação de um app Win32 do Intune, `powershell.exe -ExecutionPolicy Bypass -File Uninstall-WinAutoRepair.ps1 -Password "sua senha"`. Atualizações (um MSI mais novo, autoatualização) nunca são bloqueadas.
- *Disabled* ou *Not configured*: o agente pode ser desinstalado normalmente. Outra forma de desinstalar em massa é desabilitar esta política para o grupo, esperar a aplicação e então desinstalar.
- **Password**: a senha em si ou o hash SHA-256 no formato `sha256:<64 caracteres hexadecimais>`, para que a senha em texto simples nunca fique armazenada nos dispositivos. O parâmetro `-Password` do script e a propriedade `UNINSTALL_PASSWORD` sempre recebem a senha em texto simples. Não use aspas duplas na senha.
- O serviço restringe esta chave de registro a SYSTEM (controle total) e Administrators (somente leitura). Isso protege contra usuários e remoções acidentais; **não** é uma barreira de segurança contra administradores locais.

**Comportamento além do texto de ajuda**

- A verificação roda dentro do MSI como uma ação personalizada adiada executada como SYSTEM (`WinAutoRepair.exe uninstall-check`). Executado manualmente, esse comando exige um prompt elevado e, sem ele, termina com código 5.
- Só uma política *Enabled* com senha não vazia fica ativa. O script de desinstalação do Intune localiza o produto pelo `UpgradeCode` fixo e termina com código 87 quando a senha contém aspas duplas.

| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |
|---|---|---|---|---|
| Estado da política | `Enabled` | REG_DWORD | 1 = Enabled, 0 = Disabled | não definido (Not configured) |
| Uninstall password (or sha256:<hex>) | `Password` | REG_SZ | texto, até 128 caracteres | (vazio) |

<details>
<summary>Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)</summary>

```text
Blocks removal of the WinAutoRepair agent unless the uninstall password is supplied.

Enabled with a password: "msiexec /x", Settings > Apps and "Programs and Features" fail (the change is rolled back and event 1022 is raised) unless the password is passed:
  msiexec /x {ProductCode} UNINSTALL_PASSWORD="your password" /qn
or, for an Intune Win32 app uninstall command:
  powershell.exe -ExecutionPolicy Bypass -File Uninstall-WinAutoRepair.ps1 -Password "your password"
Upgrades (a newer MSI, self-update) are never blocked.

Disabled or Not configured: the agent can be uninstalled normally. Another way to mass-uninstall is to disable this policy for the group, wait for the policy to apply, then uninstall.

Password: either the password itself, or its SHA-256 hash written as sha256:<64 hex characters> so the plain password is never stored on devices. To compute the hash in PowerShell:
  'sha256:' + (-join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes('your password')) | ForEach-Object { $_.ToString('x2') }))
Do not use double quotes in the password.

The service restricts this registry key to SYSTEM and Administrators (read only). This protects against users and accidental removal; it is not a security boundary against local administrators.
```

</details>

---

Veja também: [ARCHITECTURE.pt-BR.md](ARCHITECTURE.pt-BR.md) para entender como o agente aplica estas configurações e [SECURITY.md](../SECURITY.md#português) para a proteção contra desinstalação e o modelo de confiança da autoatualização.
