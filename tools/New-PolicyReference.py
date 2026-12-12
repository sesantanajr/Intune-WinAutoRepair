#!/usr/bin/env python3
"""Generates the policy reference from the ADMX/ADML templates.

Outputs:
  docs/POLICIES.md        English reference (ADMX/WinAutoRepair.admx + ADMX/en-US/WinAutoRepair.adml)
  docs/POLICIES.pt-BR.md  Brazilian Portuguese guide to the same policies

The templates ship English text only (Intune imports only the en-US ADML), so the Portuguese guide keeps the
English policy and option names exactly as the administrator sees them in Intune and Group Policy, and adds
Portuguese explanations (PT_DOC below). The registry layout, types, ranges and defaults of both files always come
from the ADMX/ADML, so they cannot drift from the templates.

Usage:
  python3 tools/New-PolicyReference.py            # rewrite docs/POLICIES.md and docs/POLICIES.pt-BR.md
  python3 tools/New-PolicyReference.py --check    # exit 1 if the files on disk are out of date (no writes)
"""
import argparse
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
NS = {"p": "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions"}
ROOT_KEY = "Software\\Policies\\WinAutoRepair"
WEEKDAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"]

ADMX_PATH = ROOT / "ADMX" / "WinAutoRepair.admx"
ADML_PATH = ROOT / "ADMX" / "en-US" / "WinAutoRepair.adml"

# ---------------------------------------------------------------------------------------------------------------------
# Short purposes (English) and Portuguese guide text, keyed by the policy name in the ADMX.
# The generator stops with an error when a policy has no entry, so a new policy cannot ship undocumented.
# ---------------------------------------------------------------------------------------------------------------------
EN_PURPOSE = {
    "WAR_Maintenance": "Turns scheduled maintenance on and selects the operation mode (Full, Repair only, Disk cleanup only, Audit only).",
    "WAR_Schedule": "When scheduled maintenance runs: daily, weekly, every two weeks, monthly, or every N hours, with a random delay and catch-up.",
    "WAR_OnDemand": "Runs maintenance once on the targeted devices when a new run token is delivered.",
    "WAR_Safeguards": "Conditions a laptop must meet before a run or an update starts: AC power, minimum battery, Battery Saver, metered networks.",
    "WAR_Repair": "DISM and SFC repair: where DISM gets its repair source and whether Windows Update may be used.",
    "WAR_Cleanup": "Which disk cleanup groups run (every user profile), how old files must be, and the optional destructive groups.",
    "WAR_SelfUpdate": "Lets the agent update itself from GitHub releases, an HTTPS URL or a file share, with its own schedule.",
    "WAR_UninstallProtection": "Requires a password to uninstall the agent (plain text or `sha256:<hex>`).",
}

PT_DOC = {
    "WAR_Maintenance": {
        "short": "Liga a manutenção agendada e escolhe o modo de operação (Full, Repair only, Disk cleanup only, Audit only).",
        "summary": "Liga a manutenção agendada do agente WinAutoRepair.",
        "notes": [
            "**Full**: limpeza de disco primeiro (abre espaço para o reparo) e depois `DISM /RestoreHealth` e `SFC /scannow`. É o modo recomendado.",
            "**Repair only**: só DISM e SFC. **Disk cleanup only**: só a limpeza. **Audit only**: `DISM /ScanHealth`, `SFC /verifyonly` e uma estimativa do espaço que a limpeza liberaria, sem alterar nada.",
            "*Enabled*: o agente roda conforme a política **Maintenance schedule** (padrão: quartas-feiras às 02:00, atraso aleatório de até 30 minutos e execução de recuperação depois de o dispositivo ficar desligado).",
            "*Disabled* ou *Not configured*: não há execuções agendadas. O serviço continua instalado e ainda processa **Run maintenance now (on demand)**, a autoatualização e a proteção contra desinstalação.",
            "**Verbose logging** grava cada linha de saída do DISM/SFC e cada pasta limpa no log. Use só para diagnóstico.",
            "O agente nunca reinicia o dispositivo. Quando um reparo precisa de reinício, ele registra o evento 1004 e informa no resumo (`WinAutoRepair-Summary.json`).",
        ],
    },
    "WAR_Schedule": {
        "short": "Quando a manutenção agendada roda: diária, semanal, quinzenal, mensal ou a cada N horas, com atraso aleatório e catch-up.",
        "summary": "Define quando a manutenção agendada roda. Só vale enquanto **Enable automatic maintenance** estiver habilitada.",
        "notes": [
            "*Disabled* ou *Not configured*: semanal, às quartas-feiras, 02:00, atraso aleatório de até 30 minutos, catch-up ligado.",
            "**Frequency**: Daily; Weekly e Every two weeks (nos dias marcados); Monthly, on a day of the month (dias 29 a 31 rodam no último dia dos meses mais curtos); Monthly, on the Nth checked weekday (por exemplo, a terceira quarta-feira ou a última sexta-feira); Every N hours (ancorado na hora e minuto definidos).",
            "**Random delay**: cada dispositivo soma um atraso fixo entre 0 e este valor, para que a frota não comece no mesmo minuto.",
            "**Catch-up**: se o dispositivo estava desligado ou suspenso no horário, a manutenção começa 5 minutos depois do próximo boot ou retomada (ocorrências com mais de 30 dias são ignoradas). Sem catch-up, a ocorrência perdida espera a próxima.",
            "Alterar a agenda nunca dispara uma execução para uma ocorrência que já passou.",
            "Horários são sempre no horário local do dispositivo.",
        ],
    },
    "WAR_OnDemand": {
        "short": "Executa a manutenção uma vez nos dispositivos alvo quando um novo run token é entregue.",
        "summary": "Inicia uma execução de manutenção nos dispositivos alvo assim que recebem a política, sem esperar a agenda. Funciona mesmo com **Enable automatic maintenance** desabilitada.",
        "notes": [
            "Cada novo valor de **Run token** inicia exatamente uma execução por dispositivo. Para rodar de novo, mude o token (por exemplo `INC-1234` ou `2026-12-11-A`). O mesmo token nunca roda duas vezes.",
            "**Scope**: o que a execução faz (as mesmas opções de **Operation mode**).",
            "**Ignore power and network conditions** executa mesmo na bateria abaixo do mínimo, com Battery Saver, em rede limitada ou com reinício pendente. Use só em incidentes urgentes.",
            "Uso típico: atribuir a um grupo de dispositivos afetados, definir um token e conferir `WinAutoRepair-Summary.json` ou a saída da remediação do Intune.",
        ],
    },
    "WAR_Safeguards": {
        "short": "Condições de energia e rede: tomada, bateria mínima, Economia de Bateria, redes limitadas.",
        "summary": "Condições que notebooks e tablets precisam cumprir antes de uma manutenção ou autoatualização começar. Desktops sem bateria sempre rodam.",
        "notes": [
            "*Disabled* ou *Not configured*: roda na bateria quando a carga é de pelo menos 20%, não espera a Economia de Bateria e pula o download de reparo do DISM em redes limitadas.",
            "**Require AC power** espera o carregador. **Minimum battery charge** espera a carga atingir o valor (0 = sem mínimo). **Pause while Battery Saver is on** espera enquanto a Economia de Bateria do Windows estiver ligada.",
            "**Do not download repair files or updates on metered networks**: em rede limitada (celular, hotspot ou rede marcada como limitada), o DISM só verifica (`/ScanHealth`) em vez de baixar conteúdo de reparo, e a autoatualização espera. Uma fonte de reparo local definida em **System repair (DISM and SFC)** continua sendo usada.",
            "Uma execução adiada começa sozinha quando a condição deixa de valer (conectar o carregador acorda o serviço na hora). Cada adiamento é registrado uma vez e gera o evento 1003.",
        ],
    },
    "WAR_Repair": {
        "short": "Reparo DISM e SFC: de onde o DISM obtém os arquivos de reparo e se o Windows Update pode ser usado.",
        "summary": "Define de onde o DISM obtém os arquivos necessários para reparar o repositório de componentes do Windows.",
        "notes": [
            "Todo reparo executa, em ordem: `DISM /Online /Cleanup-Image /RestoreHealth`; `SFC /scannow`; e uma segunda passada do SFC quando a primeira reparou arquivos ou não conseguiu reparar tudo.",
            "Com reinício pendente, o reparo é adiado e roda sozinho depois do próximo boot.",
            "*Disabled* ou *Not configured*: o DISM baixa o conteúdo de reparo do Windows Update (ou do WSUS / da origem definida pela política do Windows \"Specify settings for optional component installation and component repair\").",
            "**Repair source**: imagem montada ou compartilhada da mesma build e edição do Windows, por exemplo `WIM:\\\\servidor\\compartilhamento\\install.wim:3`, `ESD:\\\\servidor\\compartilhamento\\install.esd:6` ou `\\\\servidor\\compartilhamento\\mount\\Windows`. Separe várias origens com ponto e vírgula.",
            "**Use only the repair source** acrescenta `/LimitAccess`: o DISM nunca contata o Windows Update. Use em redes sem acesso à internet.",
        ],
    },
    "WAR_Cleanup": {
        "short": "Quais grupos de limpeza de disco rodam (em todos os perfis de usuário), idade mínima dos arquivos e os grupos opcionais destrutivos.",
        "summary": "Define o que a limpeza de disco remove. Ela limpa **todos os perfis de usuário** do dispositivo, não só o da conta que a executa, nunca segue links simbólicos nem junctions e ignora arquivos em uso.",
        "notes": [
            "*Disabled* ou *Not configured*: todos os grupos ficam ligados, exceto **Previous Windows installation**, **Old driver packages** e **Reset base**.",
            "**Temporary files**, **Browser caches** (Edge, Chrome, Brave, Firefox, cache do novo Teams e INetCache; cookies, senhas, histórico e extensões nunca são tocados), **Windows Update files and component store cleanup**, **Error reports, crash dumps and setup logs**, **System caches** (miniaturas, ícones, shaders, histórico do Defender) e **Recycle Bin**.",
            "**Recycle Bin** remove itens excluídos há mais de N dias, de todos os usuários e de todas as unidades fixas (0 = tudo).",
            "**Previous Windows installation** remove `Windows.old` e restos de atualização; depois disso não é mais possível voltar à versão anterior do Windows. **Old driver packages** remove versões antigas de drivers do driver store. **Reset base** acrescenta `/ResetBase` à limpeza do repositório de componentes: libera mais espaço, mas as atualizações instaladas não podem mais ser desinstaladas.",
            "**Keep temporary, cache and log files newer than N days**: arquivos temporários, de cache e de log mais novos que este número de dias são preservados (0 = qualquer idade). Caches de miniaturas e ícones são recriados pelo Windows e sempre são limpos.",
            "A limpeza do repositório de componentes (`DISM /StartComponentCleanup`) roda no máximo a cada 7 dias, depois do reparo, e nunca com reinício pendente.",
        ],
    },
    "WAR_SelfUpdate": {
        "short": "Permite que o agente se atualize sozinho a partir das versões do GitHub, de uma URL HTTPS ou de um compartilhamento, com agenda própria.",
        "summary": "Mantém o próprio agente atualizado: o serviço baixa o novo `WinAutoRepair.msi`, verifica e instala em silêncio, na agenda própria.",
        "notes": [
            "*Disabled* ou *Not configured*: o agente nunca se atualiza (implante novas versões pelo Intune).",
            "**Source** (vazio = versões oficiais no GitHub): `owner/repositório` ou `https://github.com/owner/repositório` (última versão de um repositório, por exemplo um fork); `https://servidor/caminho/WinAutoRepair-update.json` ou `.../WinAutoRepair.msi` (seu servidor web, somente HTTPS); `\\\\servidor\\compartilhamento\\WinAutoRepair` ou `D:\\Pacotes` (compartilhamento ou pasta local com o MSI e o `SHA256SUMS.txt`). Usa o proxy configurado no dispositivo.",
            "**Pin to version** instala exatamente essa versão e permanece nela (vazio = a mais recente estável).",
            "**Signer certificate thumbprint**: quando definido, só é instalado um MSI com assinatura Authenticode válida desse certificado.",
            "Todo pacote é verificado antes da instalação: hash SHA-256 da versão, `ProductName` e `UpgradeCode` do MSI e versão mais nova que a instalada (ou igual à versão fixada). A atualização espera enquanto a manutenção roda, respeita **Power and network conditions** e é confirmada após o serviço reiniciar (eventos 1030 a 1034). Instalar uma versão mais antiga nunca é permitido.",
            "A agenda de autoatualização usa os mesmos campos de **Maintenance schedule**, com padrões próprios (semanal, terça-feira às 12:00, atraso aleatório de até 120 minutos, catch-up ligado).",
        ],
    },
    "WAR_UninstallProtection": {
        "short": "Exige uma senha para desinstalar o agente (texto simples ou `sha256:<hex>`).",
        "summary": "Bloqueia a remoção do agente WinAutoRepair sem a senha de desinstalação.",
        "notes": [
            "*Enabled* com senha: `msiexec /x`, Configurações > Aplicativos e Programas e Recursos falham (a alteração é revertida e o evento 1022 é gerado) a menos que a senha seja informada: `msiexec /x {ProductCode} UNINSTALL_PASSWORD=\"sua senha\" /qn` ou, no comando de desinstalação de um app Win32 do Intune, `powershell.exe -ExecutionPolicy Bypass -File Uninstall-WinAutoRepair.ps1 -Password \"sua senha\"`. Atualizações (um MSI mais novo, autoatualização) nunca são bloqueadas.",
            "*Disabled* ou *Not configured*: o agente pode ser desinstalado normalmente. Outra forma de desinstalar em massa é desabilitar esta política para o grupo, esperar a aplicação e então desinstalar.",
            "**Password**: a senha em si ou o hash SHA-256 no formato `sha256:<64 caracteres hexadecimais>`, para que a senha em texto simples nunca fique armazenada nos dispositivos. O parâmetro `-Password` do script e a propriedade `UNINSTALL_PASSWORD` sempre recebem a senha em texto simples. Não use aspas duplas na senha.",
            "O serviço restringe esta chave de registro a SYSTEM (controle total) e Administrators (somente leitura). Isso protege contra usuários e remoções acidentais; **não** é uma barreira de segurança contra administradores locais.",
        ],
    },
}

# ---------------------------------------------------------------------------------------------------------------------
# Behavior notes that go beyond the ADML help text (verified against the engine). EXTRA_EN and EXTRA_PT must stay in
# step: same policies, same number of notes, same order. They are shown after the summary in both languages.
# ---------------------------------------------------------------------------------------------------------------------
EXTRA_EN = {
    "WAR_Maintenance": [
        "`WinAutoRepair.exe trigger` starts a cycle in the service with the effective Operation mode even when this policy is not enabled, under the normal power and network conditions. `WinAutoRepair.exe run` in a console refuses to run unless this policy is enabled or you add `--force`.",
        "Scheduled maintenance and the other sources of a cycle share one mutex: only one cycle runs at a time on a device.",
    ],
    "WAR_Schedule": [
        "An occurrence counts as on time for 20 minutes after its randomized start. Later than that it is a catch-up, which waits for the 5 minute post-boot delay (and is skipped when it is more than 30 days old or when catch-up is off).",
        "A scheduled run that is interrupted by a restart, shutdown or service stop resumes after the next boot under the normal power and network conditions.",
    ],
    "WAR_OnDemand": [
        "**Ignore power and network conditions** also skips the pending-restart deferral of the repair, the 1024 MB free-space check of the system drive and the scan-only rule for metered networks.",
        "If a run started with that option is interrupted (service stop, shutdown, restart), it resumes after the restart with the same bypass. A scheduled run resumes under the normal conditions.",
        "The token is remembered on the device as soon as its run starts, so an interrupted run resumes by itself and the same token is never started again.",
    ],
    "WAR_Safeguards": [
        "These conditions apply to every run (scheduled, on demand, `WinAutoRepair.exe trigger`, a resumed run) unless the run bypasses them: **Run maintenance now** with *Ignore power and network conditions*, and `run --force`.",
        "A scheduled self-update always waits for an unmetered network and honors the AC and battery conditions, whatever the metered-network checkbox says. `WinAutoRepair.exe update --now` skips both.",
    ],
    "WAR_Repair": [
        "The repair source and *Use only the repair source* apply to `DISM /RestoreHealth` only. The scan-only runs (*Audit only* and metered networks) never use them.",
        "DISM runs with `/English`, `/LogLevel:3` and, for the repair and the component store cleanup, `/NoRestart`. The agent never restarts the device: when the repair leaves a restart pending it raises event 1004.",
        "The repair fails instead of starting when the system drive has less than 1024 MB free, unless the run bypasses the power and network conditions.",
    ],
    "WAR_Cleanup": [
        "The native cleaner covers every profile on the device (local, domain and Entra ID accounts, signed in or not), the Windows and system-service temp folders and the Recycle Bin of every fixed drive. It runs wherever the cycle runs, including a console `WinAutoRepair.exe run`.",
        "The Windows Disk Cleanup handlers (`cleanmgr /sagerun:4242`) of the checked groups run **only inside the SYSTEM service**. A console `run` skips them (\"Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger').\") and still runs the native cleaner and the component store cleanup. *Previous Windows installation* and *Old driver packages* have no native cleaner, so they take effect only when the service runs the cycle: the schedule, **Run maintenance now** or `trigger`.",
        "Component store cleanup (`DISM /StartComponentCleanup`, plus `/ResetBase` when enabled) runs after the repair, at most every 7 days, never with a restart pending, and only in cycles that include cleanup (*Full* or *Disk cleanup only*, not *Audit only*) while *Windows Update files* or *Reset base* is checked.",
    ],
    "WAR_SelfUpdate": [
        "Before `msiexec` runs the package must pass: a matching SHA-256 (from `SHA256SUMS.txt`, a `.sha256` file or the manifest) and/or a valid Authenticode signature; the MSI `ProductName` (`WinAutoRepair`), `UpgradeCode` and `ProductVersion` (equal to the announced version); and the version rule (newer than installed, or the pinned version; never a downgrade). With neither a hash nor a signature the package is rejected with: *no integrity evidence: publish SHA256SUMS.txt (or a .sha256 file) next to the MSI, use a manifest with the SHA-256, or sign the package and set the signer thumbprint.*",
        "The official releases are not Authenticode-signed, so with the default source the evidence is the SHA-256 published in the same release. To pin a signer, sign the MSI with your own certificate and use a source you control.",
        "`WinAutoRepair.exe update --check` (download and verify, never install) and `update --now` work even when this policy is not enabled. `update --now` skips the power and metered-network conditions but still waits while a maintenance cycle runs.",
    ],
    "WAR_UninstallProtection": [
        "The check runs inside the MSI as a deferred SYSTEM custom action (`WinAutoRepair.exe uninstall-check`). Started by hand, that command needs an elevated prompt and exits with 5 otherwise.",
        "Only an *Enabled* policy with a non-empty password is active. The Intune uninstall script finds the product by its fixed `UpgradeCode` and exits with 87 when the password contains a double quote.",
    ],
}

EXTRA_PT = {
    "WAR_Maintenance": [
        "`WinAutoRepair.exe trigger` inicia um ciclo no serviço com o Operation mode efetivo mesmo que esta política não esteja habilitada, sob as condições normais de energia e rede. `WinAutoRepair.exe run` em um console se recusa a rodar se esta política não estiver habilitada, a menos que você acrescente `--force`.",
        "A manutenção agendada e as demais origens de um ciclo compartilham um único mutex: só um ciclo roda por vez em um dispositivo.",
    ],
    "WAR_Schedule": [
        "Uma ocorrência está \"no horário\" por 20 minutos depois do início com atraso aleatório. Depois disso ela é um catch-up, que espera o atraso de 5 minutos depois do boot (e é ignorado quando tem mais de 30 dias ou quando o catch-up está desligado).",
        "Uma execução agendada interrompida por reinício, desligamento ou parada do serviço é retomada depois do próximo boot, sob as condições normais de energia e rede.",
    ],
    "WAR_OnDemand": [
        "**Ignore power and network conditions** também ignora o adiamento do reparo por reinício pendente, a verificação de 1024 MB livres na unidade do sistema e a regra de somente verificar em redes limitadas.",
        "Se uma execução iniciada com essa opção for interrompida (parada do serviço, desligamento, reinício), ela é retomada depois do reinício com o mesmo bypass. Uma execução agendada é retomada sob as condições normais.",
        "O token fica registrado no dispositivo assim que a execução começa; por isso uma execução interrompida é retomada sozinha e o mesmo token nunca é iniciado de novo.",
    ],
    "WAR_Safeguards": [
        "Essas condições valem para toda execução (agendada, sob demanda, `WinAutoRepair.exe trigger`, execução retomada), a menos que a execução as ignore: **Run maintenance now** com *Ignore power and network conditions* e `run --force`.",
        "Uma autoatualização agendada sempre espera uma rede sem limite de dados e respeita as condições de tomada e bateria, qualquer que seja a caixa de rede limitada. `WinAutoRepair.exe update --now` ignora as duas.",
    ],
    "WAR_Repair": [
        "A origem de reparo e *Use only the repair source* valem somente para `DISM /RestoreHealth`. As execuções que só verificam (*Audit only* e redes limitadas) nunca as usam.",
        "O DISM roda com `/English`, `/LogLevel:3` e, no reparo e na limpeza do repositório de componentes, `/NoRestart`. O agente nunca reinicia o dispositivo: quando o reparo deixa um reinício pendente, ele gera o evento 1004.",
        "O reparo falha em vez de começar quando a unidade do sistema tem menos de 1024 MB livres, a menos que a execução ignore as condições de energia e rede.",
    ],
    "WAR_Cleanup": [
        "O limpador nativo cobre todos os perfis do dispositivo (contas locais, de domínio e do Entra ID, com sessão aberta ou não), as pastas temporárias do Windows e das contas de serviço do sistema e a Lixeira de todas as unidades fixas. Ele roda onde o ciclo rodar, inclusive em um `WinAutoRepair.exe run` no console.",
        "Os manipuladores da Limpeza de Disco do Windows (`cleanmgr /sagerun:4242`) dos grupos marcados rodam **somente dentro do serviço SYSTEM**. Um `run` no console os ignora (\"Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger').\") e ainda executa o limpador nativo e a limpeza do repositório de componentes. *Previous Windows installation* e *Old driver packages* não têm limpador nativo; por isso só têm efeito quando o serviço executa o ciclo: pela agenda, por **Run maintenance now** ou por `trigger`.",
        "A limpeza do repositório de componentes (`DISM /StartComponentCleanup`, mais `/ResetBase` quando habilitado) roda depois do reparo, no máximo a cada 7 dias, nunca com reinício pendente e só em ciclos que incluem limpeza (*Full* ou *Disk cleanup only*, não *Audit only*) enquanto *Windows Update files* ou *Reset base* estiver marcado.",
    ],
    "WAR_SelfUpdate": [
        "Antes de o `msiexec` rodar, o pacote precisa passar por: SHA-256 conferido (de `SHA256SUMS.txt`, de um arquivo `.sha256` ou do manifesto) e/ou assinatura Authenticode válida; `ProductName` (`WinAutoRepair`), `UpgradeCode` e `ProductVersion` do MSI (igual à versão anunciada); e a regra de versão (mais nova que a instalada, ou a versão fixada; nunca um rebaixamento). Sem hash nem assinatura, o pacote é rejeitado com: *no integrity evidence: publish SHA256SUMS.txt (or a .sha256 file) next to the MSI, use a manifest with the SHA-256, or sign the package and set the signer thumbprint.*",
        "As versões oficiais não têm assinatura Authenticode; com a origem padrão a evidência é o SHA-256 publicado na mesma versão. Para fixar um assinante, assine o MSI com o seu certificado e use uma origem sob seu controle.",
        "`WinAutoRepair.exe update --check` (baixa e verifica, nunca instala) e `update --now` funcionam mesmo que esta política não esteja habilitada. `update --now` ignora as condições de energia e de rede limitada, mas ainda espera enquanto uma manutenção roda.",
    ],
    "WAR_UninstallProtection": [
        "A verificação roda dentro do MSI como uma ação personalizada adiada executada como SYSTEM (`WinAutoRepair.exe uninstall-check`). Executado manualmente, esse comando exige um prompt elevado e, sem ele, termina com código 5.",
        "Só uma política *Enabled* com senha não vazia fica ativa. O script de desinstalação do Intune localiza o produto pelo `UpgradeCode` fixo e termina com código 87 quando a senha contém aspas duplas.",
    ],
}


TXT = {
    "en": {
        "file": "POLICIES.md",
        "title": "# Policy reference (ADMX/ADML)\n",
        "generated": ("> Generated by `tools/New-PolicyReference.py` from `ADMX/WinAutoRepair.admx` and "
                      "`ADMX/en-US/WinAutoRepair.adml` (revision %s). Do not edit by hand. "
                      "Versão em português: [POLICIES.pt-BR.md](POLICIES.pt-BR.md).\n"),
        "intro": ("WinAutoRepair %s has **%d policies** in a single category, **Computer Configuration > Administrative Templates > %s** "
                  "(in Intune: *Imported Administrative templates* > Computer Configuration > %s). They are machine policies and write to "
                  "`HKLM\\%s`. The templates require Windows 11, version 24H2 or later, with the WinAutoRepair agent installed.\n"),
        "language": ("Only the en-US ADML is shipped, so Intune and Group Policy show the English names used below. "
                     "The pt-BR ADML of 2.x was removed in 3.0.\n"),
        "conventions_title": "## Conventions\n",
        "conventions": [
            "**Not configured** and **Disabled** behave the same for all eight policies: the built-in defaults apply. For *Enable automatic maintenance*, *Run maintenance now*, *Agent self-update* and *Uninstall protection* that means the feature is off.",
            "**Enabled** writes every setting of the form to the registry. A value that is missing or not a number falls back to the default; numbers outside the allowed range are clamped to it.",
            "The **Default** column is the value the form shows when you enable the policy and the value the agent uses when the registry value is missing.",
            "Booleans are `REG_DWORD` `1`/`0`, lists are `REG_DWORD` with the number shown, text boxes are `REG_SZ`. The policy state itself (*Enabled*/*Disabled*) is the `REG_DWORD` named in the first row of every table.",
            "The agent reads the policy live: a change takes effect within seconds, without a restart. `WinAutoRepair.exe policy` prints the effective values (the uninstall password is never printed).",
        ],
        "summary_title": "## Policies at a glance\n",
        "summary_header": "| # | Policy | Registry key (`HKLM\\SOFTWARE\\Policies\\...`) | Purpose |\n|---|---|---|---|",
        "id_line": "*ID:* `%s` &nbsp;·&nbsp; *Key:* `HKLM\\%s`\n",
        "header": "\n| Option | Value name | Type | Allowed values | Default |\n|---|---|---|---|---|",
        "state_label": "Policy state",
        "state_values": "1 = Enabled, 0 = Disabled",
        "state_default": "not set (Not configured)",
        "empty": "(empty)",
        "checked": "1 (checked)",
        "unchecked": "0 (unchecked)",
        "text": "text, up to %s characters",
        "days_label": "Days (one checkbox per weekday)",
        "days_default": "%s checked",
        "extra_title": "**Behavior beyond the help text**\n",
        "details": "Full help text (as shown in Intune and Group Policy)",
        "footer": "\n---\n\nSee also: [ARCHITECTURE.md](ARCHITECTURE.md) for how the agent applies these settings, and [SECURITY.md](../SECURITY.md) for the uninstall protection and self-update trust model.\n",
    },
    "pt-BR": {
        "file": "POLICIES.pt-BR.md",
        "title": "# Referência das políticas (ADMX/ADML)\n",
        "generated": ("> Gerado por `tools/New-PolicyReference.py` a partir de `ADMX/WinAutoRepair.admx` e "
                      "`ADMX/en-US/WinAutoRepair.adml` (revisão %s). Não edite à mão. "
                      "English version: [POLICIES.md](POLICIES.md).\n"),
        "intro": ("O WinAutoRepair %s tem **%d políticas** em uma única categoria, **Configuração do Computador > Modelos Administrativos > %s** "
                  "(no Intune: *Imported Administrative templates* > Computer Configuration > %s). São políticas de computador e gravam em "
                  "`HKLM\\%s`. Os modelos exigem Windows 11, versão 24H2 ou posterior, com o agente WinAutoRepair instalado.\n"),
        "language": ("Os modelos têm apenas o ADML en-US, então o Intune e o Group Policy mostram os nomes em inglês usados abaixo; "
                     "por isso os **nomes das políticas e das opções permanecem em inglês** neste guia. "
                     "O ADML pt-BR da série 2.x foi removido na 3.0.\n"),
        "conventions_title": "## Convenções\n",
        "conventions": [
            "**Not configured** e **Disabled** se comportam do mesmo jeito nas oito políticas: valem os padrões internos. Em *Enable automatic maintenance*, *Run maintenance now*, *Agent self-update* e *Uninstall protection* isso significa que o recurso fica desligado.",
            "**Enabled** grava no registro todas as configurações do formulário. Um valor ausente ou que não seja número volta ao padrão; números fora da faixa permitida são ajustados para o limite da faixa.",
            "A coluna **Padrão** é o valor que o formulário mostra ao habilitar a política e o valor que o agente usa quando o valor do registro não existe.",
            "Booleanos são `REG_DWORD` `1`/`0`, listas são `REG_DWORD` com o número indicado e caixas de texto são `REG_SZ`. O estado da própria política (*Enabled*/*Disabled*) é o `REG_DWORD` da primeira linha de cada tabela.",
            "O agente lê a política em tempo real: a mudança vale em segundos, sem reiniciar. `WinAutoRepair.exe policy` mostra os valores efetivos (a senha de desinstalação nunca é exibida).",
        ],
        "summary_title": "## Visão geral\n",
        "summary_header": "| # | Política | Chave de registro (`HKLM\\SOFTWARE\\Policies\\...`) | Finalidade |\n|---|---|---|---|",
        "id_line": "*ID:* `%s` &nbsp;·&nbsp; *Chave:* `HKLM\\%s`\n",
        "header": "\n| Opção | Nome do valor | Tipo | Valores permitidos | Padrão |\n|---|---|---|---|---|",
        "state_label": "Estado da política",
        "state_values": "1 = Enabled, 0 = Disabled",
        "state_default": "não definido (Not configured)",
        "empty": "(vazio)",
        "checked": "1 (marcado)",
        "unchecked": "0 (desmarcado)",
        "text": "texto, até %s caracteres",
        "days_label": "Days (uma caixa por dia da semana)",
        "days_default": "%s marcado",
        "extra_title": "**Comportamento além do texto de ajuda**\n",
        "details": "Texto de ajuda completo (em inglês, como aparece no Intune e no Group Policy)",
        "footer": "\n---\n\nVeja também: [ARCHITECTURE.pt-BR.md](ARCHITECTURE.pt-BR.md) para entender como o agente aplica estas configurações e [SECURITY.md](../SECURITY.md#português) para a proteção contra desinstalação e o modelo de confiança da autoatualização.\n",
    },
}


def strings(adml_root):
    return {s.get("id"): (s.text or "") for s in adml_root.iterfind(".//p:stringTable/p:string", NS)}


def ref(text, kind="string"):
    m = re.match(r"\$\(%s\.([^)]+)\)" % kind, text or "")
    return m.group(1) if m else None


def esc(text):
    return (text or "").replace("|", "\\|").replace("\r", "").replace("\n", " ").strip()


def clean_label(text):
    return esc(text).rstrip(":").strip()


def load_policies(admx, adml):
    """Returns the policies of the ADMX in document order, with their options resolved against the ADML."""
    s = strings(adml)
    pres = {p.get("id"): p for p in adml.iterfind(".//p:presentationTable/p:presentation", NS)}
    policies = []
    for pol in admx.iterfind(".//p:policies/p:policy", NS):
        entry = {
            "id": pol.get("name"),
            "name": s[ref(pol.get("displayName"))],
            "explain": s[ref(pol.get("explainText"))],
            "key": pol.get("key"),
            "state_value": pol.get("valueName"),
            "elements": [],
        }
        presentation = pres[ref(pol.get("presentation"), "presentation")]
        labels, defaults = {}, {}
        for ctl in presentation:
            rid = ctl.get("refId")
            if not rid:
                continue
            tag = ctl.tag.split("}")[1]
            if tag == "textBox":
                lab = ctl.find("p:label", NS)
                labels[rid] = lab.text if lab is not None else ""
                dv = ctl.find("p:defaultValue", NS)
                defaults[rid] = dv.text if dv is not None and dv.text else None
            else:
                labels[rid] = ctl.text or ""
                if tag == "checkBox":
                    defaults[rid] = ctl.get("defaultChecked") == "true"
                elif tag == "decimalTextBox":
                    defaults[rid] = ctl.get("defaultValue", "")
                elif tag == "dropdownList":
                    defaults[rid] = int(ctl.get("defaultItem", "0"))
        elements = pol.find("p:elements", NS)
        for el in (elements if elements is not None else []):
            tag = el.tag.split("}")[1]
            eid = el.get("id")
            item = {"tag": tag, "id": eid, "value": el.get("valueName"), "label": labels.get(eid, ""), "default": defaults.get(eid)}
            if tag == "decimal":
                item["min"], item["max"] = el.get("minValue"), el.get("maxValue")
            elif tag == "text":
                item["max_length"] = el.get("maxLength", "")
            elif tag == "enum":
                item["items"] = [
                    (it.find("p:value/p:decimal", NS).get("value"), s[ref(it.get("displayName"))])
                    for it in el.iterfind("p:item", NS)
                ]
            entry["elements"].append(item)
        policies.append(entry)
    return policies


def display_key(key):
    """Registry path for display: the ADMX writes 'Software\\Policies\\...'; the agent and the docs use SOFTWARE."""
    return "HKLM\\SOFTWARE" + key[len("Software"):]


def option_rows(policy, T):
    """Table rows (option, value name, type, allowed values, default) for one policy."""
    rows = [(T["state_label"], "`%s`" % policy["state_value"], "REG_DWORD", T["state_values"], T["state_default"])]
    elements = policy["elements"]
    i = 0
    while i < len(elements):
        el = elements[i]
        # Seven consecutive weekday checkboxes become one row.
        if el["tag"] == "boolean" and el["id"] == WEEKDAYS[0] and [e["id"] for e in elements[i:i + 7]] == WEEKDAYS:
            checked = [e["id"] for e in elements[i:i + 7] if e["default"]]
            rows.append((T["days_label"], ", ".join("`%s`" % d for d in WEEKDAYS), "REG_DWORD", "1 / 0",
                         T["days_default"] % ", ".join(checked) if checked else "0"))
            i += 7
            continue
        tag = el["tag"]
        if tag == "boolean":
            typ, values = "REG_DWORD", "1 / 0"
            default = T["checked"] if el["default"] else T["unchecked"]
        elif tag == "decimal":
            typ, values = "REG_DWORD", "%s – %s" % (el["min"], el["max"])
            default = str(el["default"])
        elif tag == "text":
            typ, values = "REG_SZ", T["text"] % el["max_length"]
            default = el["default"] if el["default"] else T["empty"]
        elif tag == "enum":
            typ = "REG_DWORD"
            values = "<br>".join("%s = %s" % (v, esc(name)) for v, name in el["items"])
            v, name = el["items"][el["default"] or 0]
            default = "%s = %s" % (v, esc(name))
        else:
            raise SystemExit("Unsupported ADMX element type: %s" % tag)
        rows.append((clean_label(el["label"]), "`%s`" % el["value"], typ, values, esc(default)))
        i += 1
    return rows


def render(lang, admx, adml, policies):
    T = TXT[lang]
    s = strings(adml)
    revision = admx.get("revision")
    version = "%s" % revision
    root_name = s["WAR_Root"]

    for p in policies:
        if p["id"] not in PT_DOC or p["id"] not in EN_PURPOSE or p["id"] not in EXTRA_EN or p["id"] not in EXTRA_PT:
            raise SystemExit("Policy %s has no entry in EN_PURPOSE/PT_DOC/EXTRA_EN/EXTRA_PT in tools/New-PolicyReference.py" % p["id"])
        if len(EXTRA_EN[p["id"]]) != len(EXTRA_PT[p["id"]]):
            raise SystemExit("EXTRA_EN and EXTRA_PT differ in length for policy %s" % p["id"])
        if not p["key"].lower().startswith(ROOT_KEY.lower()):
            raise SystemExit("Policy %s writes outside %s" % (p["id"], ROOT_KEY))

    out = [T["title"], T["generated"] % revision]
    out.append(T["intro"] % (version, len(policies), root_name, root_name, "SOFTWARE\\Policies\\WinAutoRepair"))
    out.append(T["language"])
    out.append(T["conventions_title"])
    out.extend("- %s" % c for c in T["conventions"])
    out.append("")
    out.append(T["summary_title"])
    out.append(T["summary_header"])
    for n, p in enumerate(policies, 1):
        anchor = re.sub(r"[^a-z0-9 -]", "", p["name"].lower()).replace(" ", "-")
        rel_key = display_key(p["key"])[len("HKLM\\SOFTWARE\\Policies\\"):]
        purpose = EN_PURPOSE[p["id"]] if lang == "en" else PT_DOC[p["id"]]["short"]
        out.append("| %d | [%s](#%s) | `%s` | %s |" % (n, p["name"], anchor, rel_key, esc(purpose)))
    out.append("")

    for p in policies:
        out.append("\n## %s\n" % p["name"])
        out.append(T["id_line"] % (p["id"], display_key(p["key"])[len("HKLM\\"):]))
        if lang == "en":
            out.append(p["explain"].strip().split("\n\n")[0].strip() + "\n")
            extra = EXTRA_EN[p["id"]]
        else:
            doc = PT_DOC[p["id"]]
            out.append(doc["summary"] + "\n")
            out.extend("- %s" % note for note in doc["notes"])
            out.append("")
            extra = EXTRA_PT[p["id"]]
        out.append(T["extra_title"])
        out.extend("- %s" % note for note in extra)
        out.append("")
        out.append(T["header"].lstrip("\n"))
        for r in option_rows(p, T):
            out.append("| %s | %s | %s | %s | %s |" % r)
        out.append("")
        out.append("<details>\n<summary>%s</summary>\n" % T["details"])
        out.append("```text")
        out.append(p["explain"].strip())
        out.append("```\n\n</details>")
    out.append(T["footer"])
    return re.sub(r"\n{3,}", "\n\n", "\n".join(out)).rstrip("\n") + "\n"


def main():
    parser = argparse.ArgumentParser(description="Generate docs/POLICIES.md and docs/POLICIES.pt-BR.md from the ADMX/ADML.")
    parser.add_argument("--check", action="store_true", help="do not write; exit 1 when the files on disk are out of date")
    args = parser.parse_args()

    admx = ET.parse(ADMX_PATH).getroot()
    adml = ET.parse(ADML_PATH).getroot()
    policies = load_policies(admx, adml)

    stale = []
    for lang in ("en", "pt-BR"):
        target = ROOT / "docs" / TXT[lang]["file"]
        text = render(lang, admx, adml, policies)
        if args.check:
            if not target.exists() or target.read_text(encoding="utf-8") != text:
                stale.append(target.name)
            continue
        target.write_text(text, encoding="utf-8", newline="\n")
        print("docs/%s written (%d policies)" % (target.name, len(policies)))

    if args.check:
        if stale:
            print("Out of date: %s. Run: python3 tools/New-PolicyReference.py" % ", ".join(stale))
            return 1
        print("docs/POLICIES*.md are up to date")
    return 0


if __name__ == "__main__":
    sys.exit(main())
