<p align="center">
  <img src="docs/images/cover.png" alt="Intune-WinAutoRepair - instalador MSI de 64 bits, serviço SYSTEM e políticas ADMX/ADML para SFC, DISM e Limpeza de Disco" width="100%">
</p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release&logo=windows" alt="Última versão"></a>
  <img src="https://img.shields.io/badge/installer-MSI%20x64%20%2B%20.intunewin-0078D4?logo=windows" alt="Instalador MSI">
  <img src="https://img.shields.io/badge/runs%20as-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="Serviço SYSTEM">
  <img src="https://img.shields.io/badge/managed%20by-Intune%20%26%20GPO%20(ADMX)-0078D4" alt="Intune e GPO">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
</p>

<p align="center">
  <a href="README.md">English</a> · <b>Português (Brasil)</b> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio">Wiki</a> · <a href="docs/POLICIES.pt-BR.md">Referência de políticas</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

# Intune-WinAutoRepair

**Dispositivos Windows com autorreparo, gerenciados como qualquer outra configuração do Intune ou da Política de Grupo.**

O Intune-WinAutoRepair é um serviço nativo do Windows (`WinAutoRepair.exe`, executado como `NT AUTHORITY\SYSTEM`) distribuído em um pacote do Windows Installer de 64 bits (`WinAutoRepair.msi`) e configurado inteiramente por meio de **modelos administrativos ADMX/ADML** no **Microsoft Intune** ou na **Política de Grupo do Active Directory**.

Na agenda que você definir, ele executa **DISM**, **SFC** e uma **Limpeza de Disco silenciosa (`cleanmgr`)** na Sessão 0 — sem janelas, sem prompts e sem depender da política de execução do PowerShell —, grava **logs CMTrace e um resumo em JSON na pasta de logs da Intune Management Extension** e **retoma exatamente de onde parou** caso o dispositivo esteja desligado, em suspensão ou seja reiniciado no meio de um ciclo. A partir da **v2.1**, ele também pode **manter a si mesmo atualizado** em uma agenda própria.

---

## Conteúdo

- [O que há de novo na 2.1](#o-que-há-de-novo-na-21)
- [Destaques](#destaques)
- [Como funciona](#como-funciona)
- [Requisitos](#requisitos)
- [Início rápido com o Microsoft Intune](#início-rápido-com-o-microsoft-intune)
- [Implantação com Política de Grupo (GPO)](#implantação-com-política-de-grupo-gpo)
- [Catálogo de políticas](#catálogo-de-políticas)
- [Comportamento de energia](#comportamento-de-energia)
- [Agendamento](#agendamento)
- [Autoatualização do agente](#autoatualização-do-agente)
- [Resiliência e checkpoints](#resiliência-e-checkpoints)
- [Logs, eventos e monitoramento](#logs-eventos-e-monitoramento)
- [Linha de comando](#linha-de-comando)
- [Capturas de tela](#capturas-de-tela)
- [Compilação a partir do código-fonte](#compilação-a-partir-do-código-fonte)
- [Solução de problemas](#solução-de-problemas)
- [Documentação](#documentação)
- [Licença](#licença)

---

## O que há de novo na 2.1

| Área | Alteração |
|---|---|
| ⚡ **Energia** | **Não exige mais tomada por padrão.** Quando a política de *Salvaguardas* não está configurada (ou está desabilitada), a manutenção também é executada na bateria e aguarda apenas enquanto a carga estiver **abaixo de 20%**. *Exigir tomada (AC)…* continua disponível, e há uma nova opção *Pausar enquanto a Economia de bateria…*. |
| 🔄 **Autoatualização do agente** | Nova categoria de políticas **08 - Autoatualização do Agente (MSI)**: o serviço verifica, baixa, valida (SHA-256 e/ou Authenticode, UpgradeCode, ProductVersion) e instala versões mais recentes do `WinAutoRepair.msi` **em agenda própria** — por horário, dias da semana, semanalmente, quinzenalmente, mensalmente ou a cada N horas — a partir do **GitHub Releases**, de uma **URL HTTPS / manifesto JSON** ou de um **compartilhamento de rede**. |
| 🗓️ **Agendamento** | Nova frequência **A cada N horas** (1–168 h). *Mensal por dia do mês* agora é exata (o dia 30 é executado no dia 30; meses mais curtos usam o último dia). O `status` mostra a **próxima execução real**, incluindo o jitter do dispositivo. |
| 📶 **Redes tarifadas** | A detecção agora usa o custo da conexão do Windows (Wi-Fi/Ethernet tarifados, hotspot do celular, celular, roaming, limite de dados excedido) — o mesmo sinal usado pelo Windows Update — em vez de apenas adaptadores de celular. |
| 📦 **MSI** | Início automático atrasado (conforme documentado), condições de inicialização para `.NET Framework 4.8` e Windows de 64 bits, versão com fonte única em `Directory.Build.props`, codepage Windows-1252, `INSTALL_LOCAL_ADMX` lembrado entre atualizações, pasta de logs do IME nunca removida e asset do manifesto de atualização publicado a cada release. |
| 🧾 **Logs** | As mensagens de adiamento não se repetem mais a cada 1% de variação da bateria. Novos eventos **1030–1034** para a autoatualização. |

Detalhes completos: **[CHANGELOG.md](CHANGELOG.md)** · Notas de atualização: **[Wiki › Atualizando da 2.0](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Atualizando-da-2.0)**.

---

## Destaques

- 🛠️ **Reparo de integridade** — `DISM /Online /Cleanup-Image` (`RestoreHealth`, `Smart`, `ScanHealth`, `CheckHealth`) com `/Source` + `/LimitAccess` opcionais para ambientes WSUS/offline, `sfc /scannow` ou `/verifyonly` com análise do `CBS.log` independente de idioma e escalonamento automático (SFC falha → DISM RestoreHealth → segunda passagem do SFC), `StartComponentCleanup` do WinSxS opcional (com `/ResetBase`) e modo **Somente Auditoria** para grupos piloto.
- 🧹 **Limpeza de Disco silenciosa** — todas as **28 categorias de "Limpar arquivos do sistema"**, selecionáveis por política (`cleanmgr /sagerun:4242` na Sessão 0), com medição exata dos bytes liberados, além de limpeza multiusuário opcional de `%TEMP%`, Lixeira, `C:\Windows\Temp` e do cache de download do Windows Update.
- 🗓️ **Agendamento flexível** — diário, semanal (quaisquer dias da semana), quinzenal, mensal em dia fixo, mensal no N-ésimo dia da semana (ex.: *3ª quarta-feira*, após a Patch Tuesday) e a cada N horas, com jitter determinístico por dispositivo e janela de manutenção opcional.
- 🔁 **Resiliência** — executa janelas perdidas no próximo boot/despertar, grava um **diário de checkpoints por etapa** no desligamento e retoma apenas a etapa inacabada, com limite antiloop.
- 🛡️ **Salvaguardas** — limite de bateria ou exigência de tomada, Economia de bateria, redes tarifadas, espaço livre mínimo, adiamento por reinicialização pendente, prioridade de CPU e tempo limite global.
- 🔄 **Autoatualização** — upgrades do MSI agendados, verificados e transacionais, sem precisar reenviar o aplicativo (v2.1+).
- ⚡ **Política em tempo real** — o `RegNotifyChangeKeyValue` aplica alterações do Intune/GPO e tokens de execução sob demanda em menos de um segundo.
- 📄 **Logs nativos do Intune** — log CMTrace, logs do DISM/SFC e resumo em JSON em `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (incluídos em *Coletar diagnósticos*), além de entradas no Log de Eventos do Windows.
- 🧩 **Zero dependências** — C# em .NET Framework 4.8 (nativo no Windows 10 1903+/11), sem PowerShell em tempo de execução, funcionando sob restrições de script do AppLocker/WDAC.

---

## Como funciona

```mermaid
flowchart LR
    subgraph Admin["Microsoft Intune / Política de Grupo"]
        ADMX["WinAutoRepair.admx / .adml<br/>perfil de configuração"]
        PKG["WinAutoRepair.msi<br/>(ou .intunewin)"]
    end

    subgraph Device["Windows 10 / 11 / Server — Sessão 0 (SYSTEM)"]
        POL[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair")]
        SVC["Serviço WinAutoRepair<br/>WinAutoRepair.exe (x64)"]
        STATE[("HKLM\\SOFTWARE\\WinAutoRepair<br/>estado + diário de checkpoints")]
        RUN["Cleanmgr · DISM · SFC<br/>(prioridade Abaixo do Normal)"]
        LOGS["IME\\Logs\\WinAutoRepair*.log<br/>Summary.json · Log de Eventos"]
        UPD["Autoatualização<br/>GitHub · HTTPS · UNC"]
    end

    PKG -->|instala| SVC
    ADMX -->|grava| POL
    POL ==>|RegNotifyChangeKeyValue| SVC
    SVC <--> STATE
    SVC --> RUN --> LOGS
    SVC -.->|msiexec agendado e verificado| UPD
```

Arquitetura, máquina de estados e detalhes internos do MSI: **[docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md)**.

---

## Requisitos

| Item | Requisito |
|---|---|
| Sistema operacional | Windows 10 / 11 (x64) ou Windows Server 2016 – 2025 |
| Runtime | .NET Framework 4.8 ou posterior (nativo no Windows 10 1903+, Windows 11 e Server 2022+; o MSI verifica) |
| Gerenciamento | Microsoft Intune (*Modelos administrativos importados*) ou Política de Grupo do Active Directory |
| Direitos | Instala por máquina; o serviço é executado como `LocalSystem` |

---

## Início rápido com o Microsoft Intune

Baixe o **[release](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest)** mais recente: `WinAutoRepair.intunewin`, `WinAutoRepair.msi`, `WinAutoRepair-ADMX.zip`, `WinAutoRepair-IntuneScripts.zip`, `WinAutoRepair-update.json` e `SHA256SUMS.txt`.

**1. Implante o agente** — *Aplicativos › Windows › Adicionar › Aplicativo do Windows (Win32)* com `WinAutoRepair.intunewin`:

| Configuração | Valor |
|---|---|
| Comando de instalação | `msiexec /i "WinAutoRepair.msi" /qn /norestart` |
| Comando de desinstalação | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1` (incluído no `.intunewin`; remove o produto pelo UpgradeCode, portanto continua funcionando após as autoatualizações) |
| Comportamento da instalação | Sistema |
| Regra de detecção | **Script personalizado** `Intune/Win32App/Detect-WinAutoRepair.ps1` (versão ≥ linha de base) — recomendado e obrigatório se você habilitar a autoatualização. A detecção pelo código de produto do MSI também funciona quando você **não** usa a autoatualização. |
| Atribuição | Obrigatória, grupos de dispositivos |

> O upload de um MSI de aplicativo de linha de negócios (LOB) também funciona (`/qn /norestart`), mas aplicativos LOB detectam pelo código de produto — não os combine com a autoatualização. Veja **[Implantação com o Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune)**.

**2. Importe os modelos** — *Dispositivos › Configuração › Importar ADMX*: `ADMX/WinAutoRepair.admx` + `ADMX/en-US/WinAutoRepair.adml` (o Intune aceita somente o ADML en-US).

**3. Crie o perfil** — *Criar › Nova política › Windows 10 e posterior › Modelos › Modelos administrativos importados* e abra **Configuração do Computador › WinAutoRepair (SFC, DISM e Limpeza de Disco)**. Uma boa linha de base de produção (os nomes seguem o ADML pt-BR; no Intune, que importa somente o ADML en-US, eles aparecem em inglês):

| Categoria | Configuração |
|---|---|
| 01 - Agente e Ativação | **Habilitar o agente de manutenção automática WinAutoRepair** = Habilitada, *Reparo Completo + Limpeza configurada* |
| 02 - Agendamento e Janela de Manutenção | **Calendário de manutenção (frequência, dias e horário)** = Habilitada, Semanal, quarta-feira 02:00, dispersão aleatória de 30 min |
| 03 - Resiliência (Máquina Desligada e Retomada) | Habilitada, recuperação + retomada + checkpoints (padrões) |
| 04 - Condições de Energia, Rede e Sistema | Não configurada (executa na bateria com carga ≥ 20%) — ou Habilitada com *Exigir tomada (AC)…* para políticas rígidas em notebooks |
| 05 - Reparo de Integridade (DISM e SFC) | Limpeza → DISM → SFC · DISM `RestoreHealth` (ou `Smart`) · SFC `/scannow` |
| 06 - Limpeza de Disco Silenciosa (Cleanmgr) | **Limpeza de Disco (cleanmgr) - Seleção de arquivos do sistema** = Habilitada (categorias padrão) |
| 07 - Logs no Intune (IME) e Pós-Execução | Não configurada (pasta de logs do IME, CMTrace, JSON, Log de Eventos) |
| 08 - Autoatualização do Agente (MSI) | **Autoatualização do agente (WinAutoRepair.msi)** = Habilitada, GitHub Releases, *Somente versões estáveis* · **Agenda da autoatualização (frequência, dias e horário)** = Semanal, terça-feira 12:00, dispersão aleatória de 120 min |

**4. (Opcional) Monitore** — *Remediações* com `Intune/Remediation/*.ps1` e *Conformidade personalizada* com `Intune/Compliance/*`. Passo a passo: **[Wiki › Implantação com o Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune)**.

---

## Implantação com Política de Grupo (GPO)

1. Copie `ADMX/WinAutoRepair.admx` para o Central Store (`\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions`) e os arquivos ADML `en-US` / `pt-BR` para as respectivas pastas de idioma.
2. Atribua o `WinAutoRepair.msi` em *Configuração do Computador › Políticas › Configurações de Software › Instalação de software* (**Atribuído**) ou implante-o com a sua ferramenta de distribuição de software (`msiexec /i WinAutoRepair.msi /qn /norestart`).
3. Configure **Configuração do Computador › Políticas › Modelos Administrativos › WinAutoRepair (SFC, DISM e Limpeza de Disco)**.

Em máquinas autônomas, `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1` também copia os modelos para `C:\Windows\PolicyDefinitions` (lembrado nas atualizações). Detalhes: **[Wiki › Implantação com GPO](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-GPO)**.

---

## Catálogo de políticas

Todas as políticas são políticas de computador em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Cada política tem três estados: *Não configurada* = padrão do mecanismo, *Habilitada* = os seus valores, *Desabilitada* = desativação explícita (quando aplicável).

| Categoria | Política | Registro |
|---|---|---|
| **01 - Agente e Ativação** | Habilitar o agente de manutenção automática WinAutoRepair | `Enabled`, `OperationMode` |
| | Execução imediata sob demanda (Token de disparo remoto) | `OnDemand\*` |
| **02 - Agendamento e Janela de Manutenção** | Calendário de manutenção (6 frequências, dias, horário, dispersão aleatória) | `Schedule\*` |
| | Restringir horário permitido (Janela de Manutenção) | `MaintenanceWindow\*` |
| **03 - Resiliência (Máquina Desligada e Retomada)** | Recuperação de máquina desligada e retomada pós-reinício | `Resilience\*` |
| **04 - Condições de Energia, Rede e Sistema** | Salvaguardas de energia, rede tarifada, disco e prioridade | `Safeguards\*` |
| **05 - Reparo de Integridade (DISM e SFC)** | Estratégia e ordem de execução · DISM · Limpeza periódica do WinSxS · SFC | `Repair\*`, `DISM\*`, `WinSxSCleanup\*`, `SFC\*` |
| **06 - Limpeza de Disco Silenciosa (Cleanmgr)** | Limpeza de Disco (28 categorias) · Limpeza multiusuário de perfis e caches do sistema | `Cleanmgr\*`, `ProfileCleanup\*` |
| **07 - Logs no Intune (IME) e Pós-Execução** | Logs na pasta do Intune (CMTrace), JSON e Eventos do Windows · Reinicialização controlada pós-reparo | `Logging\*`, `Reboot\*` |
| **08 - Autoatualização do Agente (MSI)** *(2.1)* | Autoatualização do agente (WinAutoRepair.msi) · Agenda da autoatualização | `SelfUpdate\*`, `SelfUpdate\Schedule\*` |

Todos os valores, intervalos e padrões: **[docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md)** (gerado a partir do ADMX/ADML e verificado por testes unitários).

---

## Comportamento de energia

| Configuração | Na tomada | Na bateria |
|---|---|---|
| *Salvaguardas* **Não configurada / Desabilitada** (padrão) | Executa | Executa enquanto a bateria estiver ≥ **20%**; aguarda abaixo disso |
| *Carga mínima da bateria (%)…* = `0` | Executa | Sempre executa |
| *Exigir tomada (AC)…* marcado | Executa | Aguarda o carregador (inicia assim que ele for conectado) |
| *Pausar enquanto a Economia de bateria…* marcado | Executa | Aguarda enquanto a Economia de bateria / Economia de energia estiver ativa |

Desktops e VMs sem bateria nunca são afetados. Um token sob demanda com *Ignorar salvaguardas de bateria e janela de manutenção nesta execução* ignora todas essas condições. Saiba mais: **[Wiki › Energia e Salvaguardas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Energia-e-Salvaguardas)**.

---

## Agendamento

| Frequência | Exemplo |
|---|---|
| Diária | Todos os dias às 02:00 |
| Semanal | Segunda, quarta e sexta às 02:00 |
| Quinzenal | A cada duas semanas, às quartas-feiras |
| Mensal por dia do mês | Dia 15 às 03:00 (o dia 31 é executado no último dia dos meses mais curtos) |
| Mensal por dia da semana | 3ª quarta-feira às 02:00 — uma semana após a Patch Tuesday |
| A cada N horas *(2.1)* | A cada 6 horas a partir das 00:30 → 00:30, 06:30, 12:30, 18:30 |

Adicione até 240 minutos de jitter determinístico por dispositivo e, opcionalmente, uma janela de manutenção (ex.: 18:00–07:00). Saiba mais: **[Wiki › Agendamento](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Agendamento)**.

---

## Autoatualização do agente

Habilite **08 - Autoatualização do Agente (MSI) › Autoatualização do agente (WinAutoRepair.msi)** e o serviço mantém o `WinAutoRepair.msi` atualizado sozinho, na sua própria **Agenda da autoatualização** (mesmas frequências da manutenção, padrão *terça-feira às 12:00 + até 120 min de dispersão aleatória*).

```mermaid
sequenceDiagram
    participant S as Serviço WinAutoRepair (SYSTEM)
    participant R as Origem (GitHub / HTTPS / UNC)
    participant M as Windows Installer
    S->>S: janela agendada atingida, salvaguardas OK, nenhuma manutenção em execução
    S->>R: ler WinAutoRepair-update.json (ou API / manifesto / compartilhamento)
    R-->>S: versão, URL do MSI, SHA-256
    S->>R: baixar WinAutoRepair.msi → %ProgramData%\WinAutoRepair\Updates (ACL SYSTEM/Admins)
    S->>S: verificar SHA-256 / Authenticode, UpgradeCode, ProductVersion > instalada
    S->>M: msiexec /i /qn /norestart (evento 1032)
    M->>S: parar o serviço → MajorUpgrade → iniciar a nova versão
    S->>S: a nova versão confirma o sucesso (evento 1031) ou registra a falha (1033)
```

| Opção | Valores |
|---|---|
| Modo | Baixar, validar e instalar · Somente verificar e informar |
| Tipo de origem | GitHub Releases (repositório oficial ou `dono/repositório`) · URL HTTPS (`.msi` ou manifesto JSON) · Compartilhamento de rede / UNC |
| Canal | Somente versões estáveis · Estáveis e pré-lançamentos (GitHub) |
| Fixar versão | ex.: `2.1.0` para implantações em anéis; em branco = mais recente |
| Integridade | SHA-256 (política, `SHA256SUMS.txt`, `.sha256`, manifesto) **ou** Authenticode válido; opcionalmente *Exigir assinatura Authenticode válida* e fixação do *Thumbprint do certificado do assinante* |
| Rede | Proxy da máquina ou URL de proxy explícita · opcionalmente *Adiar em redes tarifadas* |
| Energia / horário | Respeitar as condições de energia da política 04 · recuperar janelas perdidas |

Controle manual: `WinAutoRepair.exe update --check` (código de saída `10` = atualização disponível) e `WinAutoRepair.exe update --now`. Uma versão que falha duas vezes é ignorada até que exista uma mais recente; downgrades são bloqueados pelo MSI. Guia completo, hospedagem corporativa (Azure Blob, web interno, compartilhamento de arquivos) e orientações de detecção no Intune: **[Wiki › Autoatualização](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Autoatualizacao)**.

---

## Resiliência e checkpoints

| Situação | O que o serviço faz |
|---|---|
| Dispositivo desligado no horário agendado | No próximo boot, aguarda `BootDelayMinutes` (padrão 5) e executa a janela perdida (*CatchUp*), até `CatchUpMaxAgeDays`. |
| Em suspensão / hibernação | Desperta no evento de retomada de energia e executa a janela perdida. |
| Reinício, desligamento ou queda de energia no meio do ciclo | `OnShutdown` encerra os processos filhos, grava as etapas concluídas e marca a execução como `Interrupted` (evento 1011); o próximo boot retoma **apenas a etapa inacabada**, até `MaxResumeAttempts`. |
| Reinicialização pendente (Windows Update) | Executa a limpeza, adia o DISM/SFC (evita o CBS `0x800F082F`) e repara logo após a reinicialização. |
| Bateria baixa / tomada exigida | Adia (evento 1003) e inicia no evento de mudança do status de energia. |
| Conexão tarifada | Executa o DISM `ScanHealth` em vez de baixar conteúdo de reparo (a menos que uma `/Source` local esteja definida). |

---

## Logs, eventos e monitoramento

Pasta padrão: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (coletada pelo *Coletar diagnósticos* do Intune).

| Arquivo | Conteúdo |
|---|---|
| `WinAutoRepair.log` | Log principal CMTrace/OneTrace (UTF-8 com BOM, com rotação) |
| `WinAutoRepair-DISM.log` | Log da sessão do DISM (`/LogLevel:3`) |
| `WinAutoRepair-SFC.log` | Linhas `[SR]` extraídas do `CBS.log` |
| `WinAutoRepair-Summary.json` | Resultado do último ciclo, legível por máquina |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Log detalhado do msiexec da última autoatualização *(2.1)* |

**Log de Eventos** (*Aplicativo*, origem `WinAutoRepair`): `1000` sucesso · `1001` aviso · `1002` falha · `1003` adiado · `1010` ciclo iniciado · `1011` interrompido/checkpoint salvo · `1020` serviço iniciado · `1021` desinstalado · `1030` atualização disponível · `1031` atualizado · `1032` instalando atualização · `1033` falha na atualização · `1034` pacote de atualização rejeitado.

Scripts prontos de **Remediações** (`Intune/Remediation`) e de **Conformidade personalizada** (`Intune/Compliance`) exibem a integridade no portal do Intune. Saiba mais: **[Wiki › Logs e Monitoramento](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Logs-e-Monitoramento)**.

---

## Linha de comando

`C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (também registrado em *App Paths*):

```powershell
WinAutoRepair.exe status [--json]      # serviço, agenda, próxima execução, último resultado, estado da autoatualização
WinAutoRepair.exe policy [--json]      # política efetiva lida do registro
WinAutoRepair.exe trigger              # pede ao serviço SYSTEM para iniciar um ciclo agora
WinAutoRepair.exe run [--force] [--audit | --repair-only | --cleanup-only]   # execução interativa (admin)
WinAutoRepair.exe update [--check] [--json]   # verifica a origem da atualização (0 = atual, 10 = atualização disponível, 1 = falha)
WinAutoRepair.exe update --now         # pede ao serviço para baixar, verificar e instalar a atualização agora
WinAutoRepair.exe version
```

Referência completa: **[Wiki › CLI](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-CLI)**.

---

## Capturas de tela

<details>
<summary><b>Mostrar capturas de tela reais (editor de Política de Grupo, serviços, registro, CMTrace, console)</b></summary>

<p align="center"><img src="docs/images/screens/gpedit-tree.png" alt="Árvore de políticas do WinAutoRepair no editor de Política de Grupo" width="100%"></p>
<p align="center"><img src="docs/images/screens/gpedit-schedule.png" alt="Política de calendário de manutenção" width="100%"></p>
<p align="center"><img src="docs/images/screens/gpedit-resilience.png" alt="Política de resiliência e checkpoints" width="100%"></p>
<p align="center"><img src="docs/images/screens/gpedit-cleanmgr.png" alt="Seleção de categorias da Limpeza de Disco" width="100%"></p>
<p align="center"><img src="docs/images/screens/services-msi.png" alt="Serviço do agente de manutenção WinAutoRepair" width="100%"></p>
<p align="center"><img src="docs/images/screens/regedit.png" alt="Valores de política em HKLM\SOFTWARE\Policies\WinAutoRepair" width="100%"></p>
<p align="center"><img src="docs/images/screens/cmtrace.png" alt="WinAutoRepair.log no CMTrace" width="100%"></p>
<p align="center"><img src="docs/images/screens/console-run.png" alt="Execução interativa da manutenção" width="100%"></p>
<p align="center"><img src="docs/images/screens/console-status.png" alt="Status do agente" width="100%"></p>

<sub>As capturas de tela foram feitas na v2.0; os modelos da 2.1 adicionam a categoria 08 e as novas opções descritas acima.</sub>
</details>

---

## Compilação a partir do código-fonte

Pré-requisitos no Windows: **SDK do .NET 8** (o WiX Toolset v5 e o `IntuneWinAppUtil.exe` são restaurados/baixados automaticamente).

```powershell
dotnet test .\WinAutoRepair.sln -c Release      # testes unitários + paridade ADMX/ADML/C#
.\tools\Build-Release.ps1                       # dist\: MSI, .intunewin, ZIPs de ADMX/Intune, manifesto de atualização, SHA256SUMS.txt
```

A versão do produto fica somente em **`Directory.Build.props`**; os testes falham se `WarConstants.Version`, o MSI ou o script de detecção divergirem. O CI compila o MSI e executa testes Pester de ponta a ponta (instalação, serviço, execuções reais como SYSTEM, validação da autoatualização, desinstalação) no Windows Server 2022 e 2025. Saiba mais: **[Wiki › Compilação](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Compilacao)**.

---

## Solução de problemas

| Sintoma | O que verificar |
|---|---|
| O ciclo agendado não iniciou | `WinAutoRepair.exe status`: o campo *Política Habilitada* deve estar como *Sim (Ativo)*; *Adiamento Ativo* mostra os motivos relacionados à bateria, à janela de manutenção ou à Economia de bateria. |
| DISM `0x800F081F` / `0x800F0906` / `0x800F0954` | Sem acesso ao conteúdo de reparo: na política **DISM - Verificação e reparo da imagem do Windows**, defina *Fonte de reparo (/Source)* como `WIM:\\server\share\install.wim:1` (+ *Bloquear acesso ao Windows Update (/LimitAccess…)*). |
| A autoatualização informa *sem evidência de integridade* | Publique `SHA256SUMS.txt` / `.sha256` ao lado do MSI, use um manifesto JSON com `sha256`, defina o *SHA-256 esperado do MSI* ou assine o MSI. |
| O Intune mostra o aplicativo como *com falha* após uma autoatualização | Altere a regra de detecção do Win32 para `Detect-WinAutoRepair.ps1` (versão ≥ linha de base). |
| A importação do novo ADMX no Intune falha | O Intune não substitui um ADMX importado no local: remova os perfis que o utilizam, exclua o modelo antigo e importe novamente `WinAutoRepair.admx` + o ADML `en-US`. |

Mais: **[Wiki › Solução de Problemas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Solucao-de-Problemas)** · **[FAQ](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-FAQ)**.

---

## Documentação

| | English | Português |
|---|---|---|
| Wiki | [Home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) | [Início](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Referência de políticas | [docs/POLICIES.md](docs/POLICIES.md) | [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md) |
| Arquitetura | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md) |
| Segurança | [SECURITY.md](SECURITY.md) | [SECURITY.md](SECURITY.md#português) |
| Changelog | [CHANGELOG.md](CHANGELOG.md) | [CHANGELOG.md](CHANGELOG.md) |

---

## Licença

Distribuído sob a **[Licença MIT](LICENSE)** © Sérgio Sant'Ana Júnior.
